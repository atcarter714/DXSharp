using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Framework.Desktop;
using DXSharp.Framework.Rendering;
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
    private ShipCamera _camera = new( );
    private FleetSimulation? _system;
    private int _ship = -1;
    readonly record struct ObservationFrame( DesktopFrame Frame, SceneAssets Assets, FleetHud Hud,
        FleetSimulation Fleet, FleetSelection Unit, float Interpolation, Vector4 Box, ReadOnlyMemory<BodyPose> Bodies );
    readonly CompiledRenderGraph<ObservationFrame> _graph;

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
        try {
            _targets = device.CreateRenderTargetHeap( 1 );
            _image = device.CreateRenderTexture( new( Width, Height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM ), _descriptors, ClearColor );
            _target = device.CreateRenderTargetView( _image, _targets, 0 );
            _depth = device.CreateDepthTarget( Width, Height );
            using var root = device.CreateTextureRootSignature( 4, linearFiltering: true, wrap: false );
            _composite = device.CreateGraphicsPipeline( root, compiler.Compile( Shader, "VS", "vs_6_0" ), compiler.Compile( Shader, "PS", "ps_6_0" ) );
            var graph = new RenderGraph<ObservationFrame>();
            graph.Import( _image, ResourceState.CopyDestination, ResourceState.CopyDestination );
            graph.AddPass( "Observation.Scene", RecordScene ).Write( _image, ResourceState.RenderTarget );
            graph.AddPass( "Observation.Composite", Composite ).Read( _image, ResourceState.PixelShaderResource );
            _graph = graph.Compile();
        } catch {
            Dispose( );
            throw;
        }
    }

    // A small game camera on the ship's hull: stars, the Sun, the worlds and the ships, and none of the map's lines,
    // labels or panels. ShipCamera decides the shot; this only draws it. The passes, in order: the sky; the worlds,
    // nearest first, over a cleared depth so they hide the sky and each other; the ships, over a cleared depth again,
    // with any a world stands in front of left out, since the worlds are flat sprites with no depth of their own.
    internal void Record( DesktopFrame frame, SceneAssets assets, FleetHud hud, FleetSimulation fleet, FleetSelection unit,
        float interpolation, Vector4 box, ReadOnlyMemory<BodyPose> bodies ) {
        if ( !unit.IsShip || !fleet.Alive( unit.Ship ) || box.Z <= 0 || box.W <= 0 ) return;
        _graph.Execute( frame.Commands, new( frame, assets, hud, fleet, unit, interpolation, box, bodies ) );
    }

    void RecordScene( ObservationFrame context ) {
        var (frame, assets, hud, fleet, unit, interpolation, _, bodies) = context;
        ReadOnlySpan<BodyPose> poses = bodies.Span;
        var commands = frame.Commands;
        if ( _system != fleet || _ship != unit.Ship ) {
            _camera = new ShipCamera( );
            _system = fleet;
            _ship = unit.Ship;
        }
        var shot = Shot( fleet, unit, assets.Hulls, interpolation );
        var view = _camera.Update( shot, (float)frame.Elapsed.TotalSeconds, (float)Width / Height, keepShipInFrame: true );
        const int width = (int)Width, height = (int)Height;
        commands.SetRenderTarget( _target, _depth, clearDepth: true );
        commands.Clear( _target, ClearColor.X, ClearColor.Y, ClearColor.Z, ClearColor.W );
        commands.SetViewport( Width, Height );

        var hudUpload = assets.Uploads[frame.FrameSlotIndex].ObservationHud;
        var sun = poses[0];
        Span<Vector3> stars = stackalloc Vector3[ShipCamera.Stars.Length];
        int starCount = 0;
        foreach ( var (direction, brightness) in ShipCamera.Stars )
            if ( view.ProjectDirection( direction, width, height ) is { } pixel ) stars[starCount++] = new( pixel, brightness );
        var sunDisc = view.ProjectBody( sun.Center, sun.Radius, width, height, minPixels: 2.5f );
        hud.RecordFeedSky( commands, assets.Hud, hudUpload, width, height, stars[..starCount], sunDisc.W is < 0 or > 1 ? new( 0, 0, 0, -1 ) : sunDisc );

        int count = poses.Length;
        Span<Vector4> discs = stackalloc Vector4[count];
        Span<float> kmPerPixel = stackalloc float[count];
        Span<float> distance = stackalloc float[count];
        Span<int> order = stackalloc int[count];
        int shown = 0;
        for ( int i = 1; i < count; ++i ) {
            if ( !ShipFeed.Shows( fleet, i ) ) continue;
            var pose = poses[i];
            var disc = view.ProjectBody( pose.Center, pose.Radius, width, height );
            if ( disc.W is < 0 or > 1 ) continue;
            // Far moons and rocks are lost in the sky; the planets stay as points of light, as they would be.
            var kind = fleet.CatalogBody( i ).Class;
            bool planet = kind is BodyClass.Terrestrial or BodyClass.SuperEarth or BodyClass.GasGiant or BodyClass.IceGiant;
            if ( disc.Z < .5f && !planet && shot.Key != i ) continue;
            discs[i] = disc;
            kmPerPixel[i] = pose.Radius / MathF.Max( disc.Z, 2 );
            distance[i] = view.Local( pose.Center ).Length( );
            order[shown++] = i;
        }
        var nearest = order[..shown];
        for ( int a = 1; a < nearest.Length; ++a )
            for ( int b = a; b > 0 && distance[nearest[b]] < distance[nearest[b - 1]]; --b )
                (nearest[b], nearest[b - 1]) = (nearest[b - 1], nearest[b]);
        commands.ClearDepthStencil( _depth );
        hud.RecordFeedBodies( commands, assets.Hud, hudUpload, fleet, discs, nearest, kmPerPixel, sun.Center, width, height,
            interpolation, ViewAxes.Of( view.View ) );

        // Independent per-frame uploads keep both cameras' instances alive through submission.
        var upload = assets.Uploads[frame.FrameSlotIndex].ObservationShips;
        if ( _instances.Length < fleet.Capacity ) _instances = new ShipInstance[fleet.Capacity];
        var instances = _instances.AsSpan( 0, fleet.ActiveCount );
        Span<int> counts = stackalloc int[assets.Hulls.RoleCount];
        fleet.FillInstances( instances, unit, interpolation: interpolation, roleCounts: counts, origin: view.Eye );
        Span<float> meshRadii = stackalloc float[counts.Length];
        for ( int role = 0; role < meshRadii.Length; ++role ) meshRadii[role] = assets.Hulls.Bounds( role ).Radius;
        int kept = ShipFeed.KeepVisible( instances, counts, fleet, view, meshRadii, interpolation, height );
        if ( kept > 0 ) {
            commands.ClearDepthStencil( _depth );
            upload.Write<ShipInstance>( instances[..kept] );
            uint start = 0;
            var star = WorldPoint.Delta( sun.Center, view.Eye );
            var toward = ViewAxes.Of( view.View ).Toward;
            for ( int role = 0; role < counts.Length; ++role ) {
                uint drawn = (uint)counts[role];
                FleetDraw.Record( commands, assets.Ships, assets.Hulls[role], upload, drawn, view.ViewProjection, start,
                    new Vector3( star.X, star.Z, star.Y ), viewToward: toward );
                FleetDraw.RecordThrusters( commands, assets.Thrusters, upload, drawn, view.ViewProjection,
                    (Environment.TickCount64 % 60000) / 1000f, start, assets.Hulls.Emitters( role ) );
                start += drawn;
            }
        }
    }

    void Composite( ObservationFrame context ) {
        var frame = context.Frame;
        var box = context.Box;
        var commands = frame.Commands;
        if ( frame.Depth is { } depth ) commands.SetRenderTarget( frame.Target, depth );
        else commands.SetRenderTarget( frame.Target );
        commands.SetViewport( (uint)frame.Size.Width, (uint)frame.Size.Height );
        commands.SetGraphicsPipeline( _composite );
        ReadOnlySpan<Vector4> constants = [new( 2 * box.X / frame.Size.Width - 1, 1 - 2 * box.Y / frame.Size.Height,
            2 * box.Z / frame.Size.Width, -2 * box.W / frame.Size.Height )];
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( constants ) );
        commands.SetGraphicsTexture( _image, 1 );
        commands.Draw( 3 );
    }

    // What the camera on this ship watches this frame, and how big the hull is.
    internal static ShipShot Shot( FleetSimulation fleet, FleetSelection unit, HullMeshes hulls, float interpolation ) =>
        ShipFeed.Shot( fleet, unit, hulls.Bounds( (int)fleet.Role( unit.Squad ) ).Radius, interpolation );

    public void Dispose() {
        _composite?.Dispose();
        _depth?.Dispose();
        _image?.Dispose();
        _targets?.Dispose();
        _descriptors.Dispose();
    }
}
