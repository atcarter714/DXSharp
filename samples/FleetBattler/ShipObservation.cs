using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Framework.Desktop;
using DXSharp.Graphics;
using DXSharp.Shaders;
using Windows.Win32.Graphics.Dxgi.Common;

namespace FleetBattler;

// Independent camera and render surface. All passes are recorded on the same direct queue,
// so the read/write transitions also order reuse of the fixed-size surface between frames.
internal sealed class ShipObservation : IDisposable {
    private const uint Width = 320, Height = 180;
    private static readonly Vector4 ClearColor = new( 0, 0, 0, 1 );
    private readonly DescriptorPool _descriptors;
    private readonly DescriptorHeap _targets;
    private readonly Texture2D _image;
    private readonly RenderTargetView _target;
    private readonly DepthTarget _depth;
    private readonly PipelineState _composite;
    private ShipInstance[] _instances = [];
    private SystemCamera? _camera;
    private FleetSimulation? _system;

    private const string Shader = """
        Texture2D CameraImage : register(t0);
        SamplerState LinearClamp : register(s0);
        cbuffer Settings : register(b0) { float4 Box; };
        struct Varying { float4 Position : SV_Position; float2 UV : TEXCOORD0; };
        Varying VS(uint id : SV_VertexID) {
            Varying o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.UV = uv;
            o.Position = float4(Box.xy + uv * Box.zw, 0, 1);
            return o;
        }
        float4 PS(Varying i) : SV_Target {
            if (any(i.UV > 1)) discard;
            return float4(CameraImage.SampleLevel(LinearClamp, i.UV, 0).rgb, 1);
        }
        """;

    internal ShipObservation( GraphicsDevice device, ShaderCompiler compiler ) {
        _descriptors = device.CreateDescriptorPool( 1 );
        _targets = device.CreateRenderTargetHeap( 1 );
        _image = device.CreateRenderTexture( new( Width, Height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM ), _descriptors, ClearColor );
        _target = device.CreateRenderTargetView( _image, _targets, 0 );
        _depth = device.CreateDepthTarget( Width, Height );
        using var root = device.CreateTextureRootSignature( 4, linearFiltering: true, wrap: false );
        _composite = device.CreateGraphicsPipeline( root, compiler.Compile( Shader, "VS", "vs_6_0" ), compiler.Compile( Shader, "PS", "ps_6_0" ) );
    }

    internal void Record( DesktopFrame frame, SceneAssets assets, FleetHud hud, FleetSimulation fleet, FleetSelection unit,
        float interpolation, Vector4 box ) {
        if ( !unit.IsShip || !fleet.Alive( unit.Ship ) || box.Z <= 0 || box.W <= 0 ) return;
        var commands = frame.Commands;
        if ( _camera is null || _system != fleet ) {
            _camera = new SystemCamera( fleet );
            _system = fleet;
        }
        var camera = _camera;
        // Aim at what the ship attends to: the body it orbits or works at, or a hostile it engages.
        var (body, contact) = fleet.CameraSubject( unit.Ship );
        bool shipShown = camera.Observe( fleet, unit, body, contact, interpolation );
        var view = camera.Frame( fleet, (float)Width / Height, interpolation );
        commands.Transition( _image, ResourceState.CopyDestination, ResourceState.RenderTarget );
        commands.SetRenderTarget( _target, _depth, clearDepth: true );
        commands.Clear( _target, ClearColor.X, ClearColor.Y, ClearColor.Z, ClearColor.W );
        commands.SetViewport( Width, Height );
        SpaceDraw.Record( commands, assets.Space, assets.Moon, assets.UseMoonMap, fleet, unit,
            view.ViewProjection, view.InverseViewProjection, (int)Width, (int)Height, view.HalfHeight,
            showSelection: false, interpolation: interpolation, origin: view.Origin );
        // The planets and moons the backdrop leaves to the world-body pass, so the body the camera aims at is in the frame.
        if ( fleet.TrueScale ) {
            Span<Vector4> bodies = stackalloc Vector4[fleet.Bodies.Length];
            for ( int i = 0; i < bodies.Length; ++i )
                bodies[i] = CelestialSystem.Project( fleet.VisualBody( i, interpolation ), view.Origin, fleet.BoardRadius, view.ViewProjection,
                    (int)Width, (int)Height, view.HalfHeight, minPixels: CelestialSystem.MinBodyPixels( fleet, i ) );
            float worldPerPixel = 2 * view.HalfHeight / Height;
            Vector2? ship = shipShown ? CommandSelection.Project( fleet.VisualPosition( unit.Ship, interpolation ), view.Origin, view.ViewProjection,
                new Vector2( Width, Height ) ) : null;
            hud.RecordObservationBodies( commands, assets.Hud, assets.ObservationHudUploads[frame.FrameSlotIndex], fleet, bodies,
                fleet.VisualBody( 0, interpolation ).Center, (int)Width, (int)Height, interpolation, ViewAxes.Of( view.View ),
                worldPerPixel, worldPerPixel / view.Far, ship );
        }
        // Independent per-frame uploads keep both cameras' instances alive through submission.
        var upload = assets.ObservationUploads[frame.FrameSlotIndex];
        if ( _instances.Length < fleet.Capacity ) _instances = new ShipInstance[fleet.Capacity];
        var instances = _instances.AsSpan( 0, fleet.ActiveCount );
        Span<int> counts = stackalloc int[assets.Hulls.RoleCount];
        fleet.FillInstances( instances, unit, interpolation: interpolation, roleCounts: counts, origin: view.Origin );
        upload.Write<ShipInstance>( instances );
        uint start = 0;
        var star = WorldPoint.Delta( fleet.VisualBody( 0, interpolation ).Center, view.Origin );
        for ( int role = 0; role < counts.Length; ++role ) {
            uint count = (uint)counts[role];
            FleetDraw.Record( commands, assets.Ships, assets.Hulls[role], upload, count, view.ViewProjection, start,
                new Vector3( star.X, star.Z, star.Y ), viewToward: ViewAxes.Of( view.View ).Toward );
            start += count;
        }
        commands.Transition( _image, ResourceState.RenderTarget, ResourceState.PixelShaderResource );
        if ( frame.Depth is { } depth ) commands.SetRenderTarget( frame.Target, depth );
        else commands.SetRenderTarget( frame.Target );
        commands.SetViewport( (uint)frame.Size.Width, (uint)frame.Size.Height );
        commands.SetGraphicsPipeline( _composite );
        ReadOnlySpan<Vector4> constants = [new( 2 * box.X / frame.Size.Width - 1, 1 - 2 * box.Y / frame.Size.Height,
            2 * box.Z / frame.Size.Width, -2 * box.W / frame.Size.Height )];
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( constants ) );
        commands.SetGraphicsTexture( _image, 1 );
        commands.Draw( 3 );
        commands.Transition( _image, ResourceState.PixelShaderResource, ResourceState.CopyDestination );
    }

    public void Dispose() {
        _composite.Dispose();
        _depth.Dispose();
        _image.Dispose();
        _targets.Dispose();
        _descriptors.Dispose();
    }
}
