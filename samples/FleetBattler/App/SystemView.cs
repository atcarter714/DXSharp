using System.Numerics;
using DXSharp.Framework.Desktop;
using DXSharp.Framework.Rendering;
using DXSharp.Graphics;

namespace FleetBattler;

// Prepares the system scene before recording. The map and ship feed share world-space body poses, then project
// them independently. FrameView holds the map projection for input, and each observer owns its GPU uploads.
internal sealed class SystemView {
    internal const int StationSlots = 1 + FleetSimulation.FacilityCount * (CelestialSystem.BodyCount - 1);
    internal const int EffectSlots = FleetSimulation.EffectCapacity + BattleDraw.RouteCapacity +
        BattleDraw.SiteEffectCapacity + FleetSimulation.FrontierRepairCapacity + CelestialSystem.BodyCount + 1;
    // Stations use an exaggerated but fixed world size in Sol, measured in km per model unit.
    private const float SolStationScale = 300;

    // VisualBodies borrows preparation storage through synchronous recording of this frame.
    internal readonly record struct Scene( FleetSimulation Fleet, CommandSelection Selection, Size Viewport, float Interpolation,
        FleetSelection? Unit, FleetSelection Selected, float Radius, CameraFrame Camera, float VisualTime,
        ReadOnlyMemory<BodyPose> VisualBodies, bool ShowResearchStation ) {
        internal WorldPoint Star => VisualBodies.Span[0].Center;
        // Every pass draws relative to the camera's render origin, so positions stay exact far from the Sun.
        internal WorldPoint Origin => Camera.Origin;
        internal Vector3 StellarCenter {
            get {
                var star = WorldPoint.Delta( Star, Origin );
                return new( star.X, star.Z, star.Y );
            }
        }
        internal Vector3 ViewToward => ViewAxes.Of( Camera.View ).Toward;
    }

    readonly record struct SceneFrame( DesktopFrame Frame, Scene Scene, float Elapsed );

    // Scratch belongs to this thread-affine renderer and is consumed during synchronous recording.
    readonly CompiledRenderGraph<SceneFrame> _graph;
    readonly int[] _roleCounts;
    int _activeCount;
    (Vector2? YardPixel, ShipInstance? Receiver) _stations;

    private readonly SceneAssets _assets;
    private readonly FleetHud _hud;
    private readonly PlayerState _player;
    private readonly FrameView _view;
    private readonly SystemCamera _camera;
    private readonly InputRouter _input;
    private readonly ShipInstance[] _instances;
    readonly BodyPose[] _visualBodies = new BodyPose[CelestialSystem.BodyCount];
    private readonly ShipInstance[] _habitatInstances = new ShipInstance[CelestialSystem.BodyCount * 2];
    private readonly BattleEffect[] _effects = new BattleEffect[EffectSlots];
    private readonly SolarRoutePreview _solarRoute = new( );
    // Effects drawn as light, one scanner cone per surveyed body; they ride in _effects' slots after the solid ones.
    private readonly BattleEffect[] _glows = new BattleEffect[CelestialSystem.BodyCount];
    // Hostile squads marked on the map this frame.
    private readonly WorldPoint[] _intelPath = new WorldPoint[48];
    private readonly double[] _intelTimes = new double[48];
    private int _intelOrbitFrame;
    private FleetSimulation? _intelFleet;
    private CivilianContact? _intelTraffic;
    private ForeignContact? _intelForeign;
    private ContactIntel? _intel;
    private int _intelPoints;
    private long _intelRefresh;

    internal SystemView( SceneAssets assets, FleetHud hud, PlayerState player, FrameView view, SystemCamera camera, InputRouter input, int shipCapacity ) {
        _assets = assets;
        _hud = hud;
        _player = player;
        _view = view;
        _camera = camera;
        _input = input;
        _instances = new ShipInstance[InstanceSlots( shipCapacity )];
        _roleCounts = new int[assets.Hulls.RoleCount];
        _graph = BuildGraph( );
    }

    // Ships, then stations, then one slot for the designer preview.
    internal static int InstanceSlots( int shipCapacity ) => Math.Max( shipCapacity, 320 ) + StationSlots + 1;

    // The host owns the back buffer and depth states. The existing pass implementations still own
    // their internal resource transitions; migrate those to graph declarations one resource at a time.
    CompiledRenderGraph<SceneFrame> BuildGraph( ) {
        var graph = new RenderGraph<SceneFrame>();
        var traffic = _assets.Traffic;
        bool computeActive = traffic.ShipCount != 0 || traffic.DebrisCount != 0;
        if ( computeActive ) {
            graph.Import( traffic.Instances, ResourceState.Common, ResourceState.Common );
            graph.Import( traffic.Bodies, ResourceState.Common, ResourceState.Common );
            graph.AddPass( "Traffic.Compute", RecordTrafficCompute )
                .Write( traffic.Instances, ResourceState.UnorderedAccess )
                .Write( traffic.Bodies, ResourceState.UnorderedAccess );
        }
        graph.AddPass( "Backdrop", c => DrawBackdrop( c.Frame, c.Scene ), layer: 100 );
        if ( computeActive ) {
            graph.AddPass( "Traffic.Draw", RecordTrafficDraw, layer: 200 )
                .Read( traffic.Instances, ResourceState.VertexAndConstantBuffer )
                .Read( traffic.Bodies, ResourceState.NonPixelShaderResource );
        }
        // Layers preserve the painter/depth order of the host target. Traffic also has a resource dependency.
        graph.AddPass( "Bodies", c => DrawWorldBodies( c.Frame, c.Scene ), layer: 300 );
        graph.AddPass( "Stations", RecordStations, layer: 400 );
        graph.AddPass( "Ships", RecordShips, layer: 500 );
        graph.AddPass( "Bloom", RecordBloom, layer: 600 ).After( "Stations" );
        graph.AddPass( "Effects", c => DrawEffects( c.Frame, c.Scene, _stations.Receiver ), layer: 700 ).After( "Bloom" );
        graph.AddPass( "HUD", RecordHud, layer: 800 ).After( "Stations" );
        graph.AddPass( "Designer", RecordDesigner, layer: 900 );
        graph.AddPass( "Observation", RecordObservation, layer: 1000 );
        return graph.Compile();
    }

    internal void Draw( DesktopFrame frame, Scene scene, float elapsed ) =>
        _graph.Execute( frame.Commands, new( frame, scene, elapsed ) );

    GpuResource Upload( DesktopFrame frame ) => _assets.Uploads[frame.FrameSlotIndex].Ships;

    void PrepareInstances( Scene scene ) {
        var fleet = scene.Fleet;
        _activeCount = fleet.CanSeeContacts ? fleet.ActiveCount : 0;
        _roleCounts.AsSpan().Clear();
        if ( _activeCount != 0 )
            fleet.FillInstances( _instances.AsSpan( 0, _activeCount ), scene.Selected, scene.Selection.Ships,
                interpolation: scene.Interpolation, roleCounts: _roleCounts, origin: scene.Origin );
    }

    void RecordStations( SceneFrame c ) =>
        _stations = DrawStations( c.Frame, c.Scene, _activeCount, Upload( c.Frame ) );

    void RecordShips( SceneFrame c ) =>
        DrawShips( c.Frame, c.Scene, _instances.AsSpan( 0, _activeCount ), _roleCounts, Upload( c.Frame ) );

    void RecordBloom( SceneFrame c ) {
        if ( !c.Scene.ShowResearchStation ) _assets.SunFlare.Apply( c.Frame, _view.ScreenBodies[0] );
    }

    void RecordHud( SceneFrame c ) {
        _view.TrafficCount = _view.ContactCount = 0;
        _view.TrafficFleet = c.Scene.Fleet;
        var hover = Hover( c.Scene );
        _view.BodyLabels.AsSpan().Clear();
        _view.SiteBadges.AsSpan().Clear();
        DrawHud( c.Frame, c.Scene, _instances.AsSpan( 0, _activeCount ),
            Upload( c.Frame ), _stations.YardPixel, hover );
    }

    void RecordDesigner( SceneFrame c ) {
        if ( !c.Scene.ShowResearchStation ) DrawDesignerPreview( c.Frame, c.Scene, Upload( c.Frame ) );
    }

    void RecordObservation( SceneFrame c ) {
        var scene = c.Scene;
        if ( !scene.ShowResearchStation && scene.Fleet.TrueScale && scene.Selection.Count == 1 && scene.Selected.IsShip && _player.Planet < 0 &&
             _player.Panels.CommandTab == CommandTab.Hidden && _player.Panels.Menu is null && _player.CurrentBriefing() is null )
            _assets.Observation.Record( c.Frame, _assets, _hud, scene.Fleet, scene.Selected, scene.Interpolation,
                FleetHud.ObservationBox( scene.Viewport.Width, scene.Viewport.Height, _player.Panels ), scene.VisualBodies );
    }

    // These spheres share scene depth with the backdrop and ships. The HUD uses a separate depth pass.
    private void DrawWorldBodies( DesktopFrame frame, Scene scene ) {
        if ( !scene.Fleet.TrueScale ) return;
        var viewport = scene.Viewport;
        var bodies = _view.ScreenBodies.AsSpan( 0, scene.Fleet.Bodies.Length );
        var axes = ViewAxes.Of( scene.Camera.View );
        float worldPerPixel = 2 * scene.Camera.HalfHeight / viewport.Height;
        _hud.RecordWorldBodies( frame.Commands, _assets.Hud, _assets.Uploads[frame.FrameSlotIndex].Hud, scene.Fleet, bodies, scene.Star,
            viewport.Width, viewport.Height, scene.Interpolation, axes, worldPerPixel, worldPerPixel / scene.Camera.Far );
    }

    // Moves the camera, publishes its matrices and the projected bodies to FrameView, and returns the scene for the passes.
    internal Scene Prepare( DesktopFrame frame, float interpolation ) {
        var fleet = _player.Fleet;
        var selection = _player.Selection;
        var viewport = _view.Viewport;
        selection.Prune( fleet );
        var unit = selection.SurveyUnit( fleet );
        var selected = unit ?? selection.Focus( fleet );
        float radius = fleet.BoardRadius;
        float aspect = (float)viewport.Width / viewport.Height;
        float seconds = (float)Math.Clamp( frame.Elapsed.TotalSeconds, 0, .1 );
        _camera.Update( fleet, interpolation, seconds );
        var cameraFrame = _camera.Frame( fleet, aspect, interpolation );
        float halfHeight = cameraFrame.HalfHeight;
        var viewProjection = _view.ViewProjection = cameraFrame.ViewProjection;
        _view.InverseViewProjection = cameraFrame.InverseViewProjection;
        _view.Origin = cameraFrame.Origin;
        _view.Navigator = fleet.Frontier && !fleet.ChartOnly && fleet.Bodies.Length > 1
            ? SystemNavigator.Resolve( fleet, _camera.TrackedBody, _camera.ViewFocus, interpolation ) : null;
        int bodyCount = fleet.Bodies.Length;
        for ( int i = 0; i < bodyCount; ++i ) {
            var pose = _visualBodies[i] = fleet.VisualBody( i, interpolation );
            _view.ScreenBodies[i] = CelestialSystem.Project( pose, cameraFrame.Origin, radius, viewProjection, viewport.Width, viewport.Height, halfHeight,
                minPixels: CelestialSystem.MinBodyPixels( fleet, i ) );
        }
        bool showResearch = _player.Panels.CommandTab == CommandTab.Research && _player.CurrentBriefing() is null;
        Scene scene = new( fleet, selection, viewport, interpolation, unit, selected, radius, cameraFrame,
            ComputeTraffic.RenderTime( fleet.WorldTick, interpolation ), _visualBodies.AsMemory( 0, bodyCount ), showResearch );
        PrepareInstances( scene );
        return scene;
    }

    // Starfield, sun and planets, plus the compute-driven debris and freighters when this system has them.
    void RecordTrafficCompute( SceneFrame c ) =>
        _assets.Traffic.RecordCompute( c.Frame.Commands, c.Scene.Fleet, c.Elapsed,
            c.Scene.Interpolation, c.Frame.FrameSlotIndex, graphOwnsOutputs: true );

    void DrawBackdrop( DesktopFrame frame, Scene scene ) {
        _assets.Particles.Begin( _view.ScreenBodies[0], scene.Viewport, scene.VisualTime );
        SpaceDraw.Record( frame.Commands, _assets.Space, _assets.Moon, _assets.UseMoonMap, scene.Fleet,
            scene.Selected, scene.Camera.ViewProjection, scene.Camera.InverseViewProjection,
            scene.Viewport.Width, scene.Viewport.Height, scene.Camera.HalfHeight,
            showSelection: scene.Unit is not null, interpolation: scene.Interpolation, origin: scene.Origin, visualBodies: scene.VisualBodies.Span );
    }

    void RecordTrafficDraw( SceneFrame c ) {
        var scene = c.Scene;
        var viewport = scene.Viewport;
        var absolute = scene.Camera.AbsoluteViewProjection;
        var traffic = _assets.Traffic;
        traffic.RecordDebris( c.Frame.Commands, absolute, viewport.Width, viewport.Height, scene.Camera.HalfHeight );
        if ( !scene.Fleet.Frontier && scene.Fleet.CanSeeContacts ) {
            var star = new Vector3( (float)scene.Star.X, (float)scene.Star.Z, (float)scene.Star.Y );
            traffic.RecordFreighters( c.Frame.Commands, _assets.Ships, _assets.Freighters, absolute,
                viewport.Height / (2 * scene.Camera.HalfHeight), star, scene.ViewToward );
        }
    }

    // Orbital sites, habitats and the Proxima receiver, written after the ships in the instance buffer. Also records
    // where each site landed on screen for picking.
    private (Vector2? YardPixel, ShipInstance? Receiver) DrawStations( DesktopFrame frame, Scene scene, int stationStart, GpuResource upload ) {
        var fleet = scene.Fleet;
        var viewport = scene.Viewport;
        var interpolation = scene.Interpolation;
        var viewProjection = scene.Camera.ViewProjection;
        var stellarCenter = scene.StellarCenter;
        float stationScale = fleet.TrueScale ? SolStationScale : 1;
        _view.SiteCount = 0;
        int nextStation = stationStart, habitatCount = 0;
        ShipInstance? receiverInstance = null;
        if ( !fleet.Frontier ) {
            Vector4 relayTint = fleet.Owner == 0 ? new( 0.48f, 1.5f, 1.8f, 1 ) : fleet.Owner == 1
                ? new( 2.1f, 0.91f, 0.5f, 1 ) : Vector4.One;
            _instances[nextStation++] = new( scene.Camera.Local( fleet.Site ), Vector2.UnitX, relayTint );
        }
        Vector2? yardPixel = null;
        for ( int body = 1; body < fleet.Bodies.Length; ++body ) {
            if ( !fleet.Frontier ) {
                if ( fleet.YardAt( body ) < 0 ) continue;
                var yardPoint = fleet.SitePosition( body, PlanetFacility.Yard, interpolation );
                var yard = scene.Camera.Local( yardPoint );
                float yardHeight = scene.Camera.Height( yardPoint );
                yardPixel = CommandSelection.Project( yard, viewProjection, new( viewport.Width, viewport.Height ), yardHeight );
                AddStation( yard, 0.77f, fleet.YardAt( body ), FleetSimulation.YardDuration, new( 1.8f, 1.42f, 0.57f, 1 ), yardHeight );
                continue;
            }
            foreach ( var facility in FleetSimulation.Facilities ) RecordSite( body, facility );
        }

        void RecordSite( int body, PlanetFacility facility ) {
            int remaining = fleet.SiteRemaining( body, facility );
            bool yard = facility == PlanetFacility.Yard && fleet.CanOpenYard( body );
            if ( FleetSimulation.Facility( facility ).Layer == SiteLayer.Surface || remaining < 0 && !yard ) return;
            var point = fleet.SitePosition( body, facility, interpolation );
            var position = scene.Camera.Local( point );
            float height = scene.Camera.Height( point );
            var pixel = CommandSelection.Project( position, viewProjection, new( viewport.Width, viewport.Height ), height );
            int duration = fleet.ConstructionDuration( facility );
            int shipRemaining = yard ? fleet.ShipRemaining( body ) : 0;
            bool producing = shipRemaining > 0;
            float orbitRadius = fleet.TrueScale ? WorldPoint.Distance( point, scene.VisualBodies.Span[body].Center ) : 0;
            // At true scale a station is drawn larger than life so it can be seen, but never so large that it dwarfs a
            // small moon or reaches down into the body it circles: at most three fifths of the body's radius and half its
            // height above the ground.
            float bodyRadius = scene.VisualBodies.Span[body].Radius;
            float limit = fleet.TrueScale ? MathF.Max( .5f, MathF.Min( bodyRadius * .6f, (orbitRadius - bodyRadius) * .5f ) ) : float.MaxValue;
            _view.ScreenSites[_view.SiteCount++] = new( pixel, body, facility, producing ? shipRemaining : remaining,
                producing ? fleet.YardQueue( body )[0].Duration : duration, producing, orbitRadius );
            var (size, tint) = facility switch {
                PlanetFacility.Yard => (0.77f, new Vector4( 1.8f, 1.42f, 0.57f, 1 )),
                PlanetFacility.Mine or PlanetFacility.Skimmer => (0.50f, new Vector4( 1.8f, 1.12f, 0.47f, 1 )),
                PlanetFacility.Lab or PlanetFacility.Observatory => (0.46f, new Vector4( 0.57f, 1.3f, 1.8f, 1 )),
                PlanetFacility.Solar => (0.52f, new Vector4( 1.25f, 1.54f, 2f, 1 )),
                PlanetFacility.Platform => (0.58f, new Vector4( 1.95f, 0.72f, 0.55f, 1 )),
                PlanetFacility.Hydroponics => (0.48f, new Vector4( 0.72f, 1.95f, 0.62f, 1 )),
                PlanetFacility.Greenhouse => (0.44f, new Vector4( 0.95f, 1.85f, 0.55f, 1 )),
                PlanetFacility.Bioreactor => (0.46f, new Vector4( 0.55f, 1.6f, 1.25f, 1 )),
                PlanetFacility.Datacenter => (0.50f, new Vector4( 1.55f, 0.78f, 1.95f, 1 )),
                PlanetFacility.ComputeStation => (0.56f, new Vector4( 1.3f, 0.95f, 2f, 1 )),
                _ => (0.55f, new Vector4( 0.63f, 1.9f, 1.35f, 1 ))
            };
            if ( !fleet.SiteEnRoute( body, facility ) || yard ) {
                if ( _assets.Receiver is not null && fleet.SystemIndex == FleetSimulation.Proxima &&
                     body == FleetSimulation.Homeworld && facility == PlanetFacility.Lab )
                    receiverInstance = Station( position, 1, remaining, duration, Vector4.One, height, limit );
                else if ( facility == PlanetFacility.Soletta )
                    _habitatInstances[habitatCount++] = Station( position, 2.72f, remaining, duration, new( 1.18f, .92f, .62f, 1 ), height, limit );
                else if ( facility == PlanetFacility.Habitat )
                    _habitatInstances[habitatCount++] = Station( position, 1.18f, remaining, duration, new( 1.15f, 1.37f, 1.85f, 1 ), height, limit );
                else AddStation( position, size, Math.Max( 0, remaining ), duration, tint, height, limit );
            }
        }
        _habitatInstances.AsSpan( 0, habitatCount ).CopyTo( _instances.AsSpan( nextStation ) );
        int receiverStart = nextStation + habitatCount;
        if ( receiverInstance is { } station ) _instances[receiverStart] = station;
        upload.Write<ShipInstance>( _instances.AsSpan( 0, receiverStart + (receiverInstance.HasValue ? 1 : 0) ) );
        var viewToward = scene.ViewToward;
        FleetDraw.Record( frame.Commands, _assets.Ships, _assets.Relay, upload, (uint)(nextStation - stationStart), viewProjection, (uint)stationStart, stellarCenter, viewToward: viewToward );
        FleetDraw.Record( frame.Commands, _assets.Ships, _assets.Habitats, upload, (uint)habitatCount, viewProjection, (uint)nextStation, stellarCenter, viewToward: viewToward );
        if ( receiverInstance.HasValue )
            FleetDraw.Record( frame.Commands, _assets.Ships, _assets.Receiver!, upload, 1, viewProjection, (uint)receiverStart, stellarCenter, viewToward: viewToward );
        return (yardPixel, receiverInstance);

        void AddStation( Vector2 position, float size, int remaining, int duration, Vector4 tint, float height, float limit = float.MaxValue ) =>
            _instances[nextStation++] = Station( position, size, remaining, duration, tint, height, limit );

        ShipInstance Station( Vector2 position, float size, int remaining, int duration, Vector4 tint, float height, float limit = float.MaxValue ) {
            float progress = 1 - Math.Clamp( (float)remaining / duration, 0, 1 );
            float extent = MathF.Min( size * stationScale, limit );
            return new( position, Vector2.UnitY, remaining > 0 ? new( 0.91f, 0.68f, 0.32f, 1 ) : tint,
                new( 0, 0, extent * (0.38f + 0.62f * progress), remaining > 0 ? -1 : 0 ), new( height, 0, 0, 0 ) );
        }
    }

    // Keep distant hulls as small contacts so they do not cover the body or station they are orbiting.
    private static float MinScale( Scene scene, float modelRadius ) {
        if ( !scene.Fleet.TrueScale ) return 0;
        float kmPerPixel = 2 * scene.Camera.HalfHeight / scene.Viewport.Height;
        float detail = Math.Clamp( MathF.Sqrt( 40 / kmPerPixel ), .33f, 1 );
        return SolarCatalog.Scale.MinShipPixels * detail * kmPerPixel / (2 * modelRadius);
    }

    // One instanced draw per hull role, with thrusters and exhaust particles for the same instances.
    private void DrawShips( DesktopFrame frame, Scene scene, Span<ShipInstance> active, Span<int> roleCounts, GpuResource upload ) {
        var fleet = scene.Fleet;
        var viewport = scene.Viewport;
        var halfHeight = scene.Camera.HalfHeight;
        var viewProjection = scene.Camera.ViewProjection;
        var visualTime = scene.VisualTime;
        var stellarCenter = scene.StellarCenter;
        if ( !active.IsEmpty ) {
            var viewToward = scene.ViewToward;
            uint firstInstance = 0;
            for ( int role = 0; role < roleCounts.Length; ++role ) {
                uint count = (uint)roleCounts[role];
                if ( count == 0 ) continue;
                FleetDraw.Record( frame.Commands, _assets.Ships, _assets.Hulls[role], upload, count, viewProjection, firstInstance, stellarCenter,
                    MinScale( scene, _assets.Hulls.Bounds( role ).Radius ), viewToward );
                FleetDraw.RecordThrusters( frame.Commands, _assets.Thrusters, upload, count, viewProjection,
                    (float)(fleet.Tick * FleetSimulation.StepSeconds), firstInstance, _assets.Hulls.Emitters( role ) );
                _assets.Particles.Exhaust( active.Slice( (int)firstInstance, (int)count ), _assets.Hulls.Emitters( role ), viewProjection,
                    viewport, viewport.Height / (2 * halfHeight), visualTime );
                firstInstance += count;
            }
        }
    }

    // Weapon pulses, routes, work and survey beams, repairs and solar tracks, then explosions and the particle pass.
    private void DrawEffects( DesktopFrame frame, Scene scene, ShipInstance? receiverInstance ) {
        var fleet = scene.Fleet;
        var selection = scene.Selection;
        var viewport = scene.Viewport;
        var interpolation = scene.Interpolation;
        var unit = scene.Unit;
        var halfHeight = scene.Camera.HalfHeight;
        var viewProjection = scene.Camera.ViewProjection;
        var origin = scene.Origin;
        int pulseCount = fleet.FillEffects( _effects.AsSpan( 0, FleetSimulation.EffectCapacity ), origin ), glowCount = 0;
        var layers = _player.Panels.Layers;
        if ( fleet.Frontier && selection.Primary >= 0 && (layers & HudLayers.Routes) != 0 ) {
            int primary = selection.Primary;
            var navigator = unit ?? new FleetSelection( fleet.SquadronOf( primary ), primary );
            // The route starts a little outside the selection ring, which the backdrop draws at least SelectionRingPixels wide.
            float worldPerPixel = halfHeight * 2 / viewport.Height;
            float clearance = MathF.Max( SpaceDraw.SelectionRadius( fleet, scene.Selected ), worldPerPixel * SpaceDraw.SelectionRingPixels ) + worldPerPixel * 7;
            pulseCount += fleet.TrueScale
                ? _solarRoute.Fill( fleet, navigator, scene.Camera, new( viewport.Width, viewport.Height ), interpolation, _effects.AsSpan( pulseCount ) )
                : fleet.RoutePhase( navigator ) == NavigationPhase.Window ? 0
                : BattleDraw.FillRoute( fleet, navigator, _effects.AsSpan( pulseCount ), origin, interpolation, clearance );
        }
        if ( fleet.Frontier ) {
            float workTime = (fleet.Tick - 1 + interpolation) * (float)FleetSimulation.StepSeconds;
            for ( int body = 1; body < fleet.Bodies.Length; ++body ) {
                foreach ( var facility in FleetSimulation.Facilities )
                    if ( fleet.SiteWorker( body, facility ) is { } worker && fleet.SiteBuilder( worker, body, facility ) is >= 0 and var builder )
                        WorkBeam( fleet.VisualPosition( builder, interpolation ), fleet.SitePosition( body, facility, interpolation ) );
                if ( fleet.ShipRemaining( body ) > 0 ) {
                    var yard = fleet.SitePosition( body, PlanetFacility.Yard, interpolation );
                    var (sine, cosine) = MathF.SinCos( workTime * 2 );
                    WorkBeam( yard, yard + new Vector2( cosine, sine ) * 3 );
                }
                if ( fleet.Planet( body ) is { SurveyUnit: { } scout } status && fleet.SurveyWorking( body ) ) {
                    // The scanner's cone of light falls on the swath under the ship, and the footprint paints what is mapped.
                    var scanner = fleet.VisualCenter( scout, interpolation );
                    var from = scanner - origin;
                    var target = scene.VisualBodies.Span[body];
                    var center = target.Center - origin;
                    float bodyHeight = scene.Camera.Height( target.Center );
                    var radial = WorldPoint.Delta( scanner, target.Center );
                    float distance = radial.Length( );
                    var outward = distance > 1e-3f ? radial / distance : Vector3.UnitX;
                    var swath = target.Center + outward * target.Radius;
                    float width = Math.Clamp( (distance - target.Radius) * 0.45f, target.Radius * 0.025f, target.Radius * 0.18f );
                    _glows[glowCount++] = BattleDraw.ScannerCone( from, swath - origin, width, workTime, 1,
                        scene.Camera.Height( scanner ), scene.Camera.Height( swath ) );
                    _effects[pulseCount++] = BattleDraw.SurveyFootprint( center, target.Radius, MathF.Atan2( outward.Y, outward.X ),
                        status.SurveyOrbits, status.SurveyProgress, workTime, bodyHeight );
                }
            }

            // Supply links: a faint dashed line from every world tied into the supply chain to the homeworld, with dashes
            // running home. A blockaded world's link turns amber and stops.
            if ( (layers & HudLayers.Links) != 0 && !fleet.ChartOnly ) {
                var home = scene.VisualBodies.Span[FleetSimulation.Homeworld].Center;
                for ( int body = 1; body < fleet.Bodies.Length; ++body )
                    if ( fleet.SuppliesHome( body ) )
                        _effects[pulseCount++] = BattleEffect.Between( scene.VisualBodies.Span[body].Center, home, origin,
                            new( Environment.TickCount64 % 3_600_000 / 1000f, fleet.IsPirateControlled( body ) ? 1 : 0, 13, 0 ) );
            }

            void WorkBeam( WorldPoint from, WorldPoint to ) =>
                _effects[pulseCount++] = BattleEffect.Between( from, to, origin, new( workTime, 0, 6, 0 ) );
        }
        if ( fleet.ReceiverOnline && receiverInstance is { } transmitter )
            _effects[pulseCount++] = BattleDraw.ReceiverSignal( transmitter.Center, fleet.Tick, interpolation, transmitter.Place.X );
        if ( fleet.Frontier ) pulseCount += BattleDraw.FillRepairs( fleet, _effects.AsSpan( pulseCount ), origin, interpolation );
        if ( fleet.TrueScale ) _assets.OrbitTracks.Draw( frame.Commands, _assets.Effects, fleet, scene.Camera, viewport.Width,
            viewport.Height, interpolation, frame.FrameSlotIndex );
        if ( pulseCount + glowCount != 0 ) {
            // Solid effects first, then the glows after them in the same upload, drawn as light over everything solid.
            _glows.AsSpan( 0, glowCount ).CopyTo( _effects.AsSpan( pulseCount ) );
            var pulses = _assets.Uploads[frame.FrameSlotIndex].Effects;
            pulses.Write<BattleEffect>( _effects.AsSpan( 0, pulseCount + glowCount ) );
            BattleDraw.Record( frame.Commands, _assets.Effects, pulses, (uint)pulseCount, viewProjection,
                viewport.Width, viewport.Height, halfHeight, effects: true );
            BattleDraw.Record( frame.Commands, _assets.Glows, pulses, (uint)glowCount, viewProjection,
                viewport.Width, viewport.Height, halfHeight, effects: true, first: (uint)pulseCount );
        }
        _assets.Particles.Explosions( _effects.AsSpan( 0, pulseCount ), viewProjection, viewport );
        _assets.Particles.Draw( frame );
    }

    // What the pointer is over in the world (ship, site or body), when no panel is under it.
    private MapHover Hover( Scene scene ) {
        var fleet = scene.Fleet;
        var selection = scene.Selection;
        var viewport = scene.Viewport;
        var interpolation = scene.Interpolation;
        var viewProjection = scene.Camera.ViewProjection;
        MapHover hover = default;
        if ( fleet.Frontier && _player.Panels.Menu is null && !_input.Gesturing && _input.Mouse is { } pointer &&
             FleetHud.Hit( new( pointer.X, pointer.Y ), viewport.Width, viewport.Height, fleet, _player.Planet, _player.Panels, selection.Count != 0, _player.CurrentBriefing( ) ).Action == HudAction.None ) {
            var pixel = new Vector2( pointer.X, pointer.Y );
            var dimensions = new Vector2( viewport.Width, viewport.Height );
            int side = (_player.Panels.Layers & HudLayers.Contacts) != 0 ? -1 : (int)FactionId.Sol;
            int ship = CommandSelection.Hit( fleet, pixel, viewProjection, scene.Origin, dimensions, side, interpolation );
            if ( ship >= 0 )
                hover = new( HoverKind.Ship, ship, CommandSelection.Project( fleet.VisualPosition( ship, interpolation ), scene.Origin, viewProjection, dimensions ), pixel );
            else if ( _view.PickSite( pixel ) is >= 0 and var site )
                hover = new( HoverKind.Site, site, _view.SitePoint( site ), pixel );
            else if ( _view.PickBody( fleet, pointer ) is >= 0 and var body )
                hover = new( HoverKind.Body, body, new( _view.ScreenBodies[body].X, _view.ScreenBodies[body].Y ), pixel );
        }
        return hover;
    }

    // Selection markers and the flight HUD, or the research station when its panel covers the screen.
    void DrawHud( DesktopFrame frame, Scene scene, Span<ShipInstance> active, GpuResource upload, Vector2? yardPixel, MapHover hover ) {
        var fleet = scene.Fleet;
        var selection = scene.Selection;
        var viewport = scene.Viewport;
        var interpolation = scene.Interpolation;
        var unit = scene.Unit;
        var selected = scene.Selected;
        var radius = scene.Radius;
        var halfHeight = scene.Camera.HalfHeight;
        var viewProjection = scene.Camera.ViewProjection;
        var hudUpload = _assets.Uploads[frame.FrameSlotIndex].Hud;
        var drag = _input.DragBox;
        Span<Vector2> kuiperLabels = stackalloc Vector2[8];
        if ( fleet.IsSol ) {
            float axis = SolarCatalog.Axis( (SolarCatalog.KuiperInnerAu + SolarCatalog.KuiperOuterAu) * 0.5f ) * radius;
            for ( int i = 0; i < kuiperLabels.Length; ++i ) {
                var (sine, cosine) = MathF.SinCos( i * MathF.Tau / kuiperLabels.Length );
                kuiperLabels[i] = CommandSelection.Project( new WorldPoint( cosine * axis, sine * axis ), scene.Origin,
                    viewProjection, new( viewport.Width, viewport.Height ) );
            }
        }
        if ( scene.ShowResearchStation ) {
            if ( frame.Depth is { } depth ) frame.Commands.ClearDepthStencil( depth );
            _hud.ResearchStation( _player.ResearchDesk, fleet, viewport.Width, viewport.Height, frame.Commands, _assets.Hud, hudUpload );
            return;
        }
        if ( !active.IsEmpty )
            BattleDraw.Record( frame.Commands, _assets.Markers, upload, (uint)active.Length, viewProjection, viewport.Width, viewport.Height, halfHeight, effects: false );
        var panels = _player.Panels;
        if ( selection.Count != 0 || _player.Planet >= 0 || (panels.Layers & HudLayers.Traffic) == 0 )
            panels.InspectedTraffic = null;
        MapHaul? inspectedHaul = null;
        if ( (panels.Layers & HudLayers.Traffic) != 0 ) {
            _view.TrafficCount = MapContacts.GatherHauls( fleet, viewProjection, scene.Origin, new( viewport.Width, viewport.Height ),
                interpolation, panels.InspectedTraffic, _view.Traffic, out inspectedHaul );
            if ( inspectedHaul is null ) panels.InspectedTraffic = null;
        }
        if ( selection.Count != 0 || _player.Planet >= 0 || (panels.Layers & HudLayers.Contacts) == 0 ||
             !fleet.CanSeeContacts || panels.InspectedForeign is { } seen &&
             (!fleet.Alive( seen.Ship ) || fleet.ShipGeneration( seen.Ship ) != seen.Generation) )
            panels.InspectedForeign = null;
        var dimensions = new Vector2( viewport.Width, viewport.Height );
        if ( fleet.Frontier && (panels.Layers & HudLayers.Contacts) != 0 )
            _view.ContactCount = MapContacts.Gather( fleet, viewProjection, scene.Origin, dimensions, interpolation, _view.Contacts );
        var contactHits = _view.ContactsShown.AsSpan( 0, _view.ContactCount );
        contactHits.Clear( );
        long wall = Environment.TickCount64;
        if ( fleet != _intelFleet || panels.InspectedTraffic != _intelTraffic || panels.InspectedForeign != _intelForeign || wall >= _intelRefresh ) {
            (_intelFleet, _intelTraffic, _intelForeign) = (fleet, panels.InspectedTraffic, panels.InspectedForeign);
            _intelOrbitFrame = inspectedHaul is { } known && MapContacts.FilesFlightPlan( fleet, known ) ? known.OrbitFrame : 0;
            _intelPoints = MapContacts.Forecast( fleet, _intelTraffic, _intelForeign, interpolation, _intelPath, out _intel,
                _intelTimes, local: _intelOrbitFrame > 0 );
            _intelRefresh = wall + 200;
        }
        int firstPoint = 0;
        if ( _intelPoints > 1 && double.IsFinite( _intelTimes[0] ) ) {
            double now = fleet.SolNow - (1 - (double)interpolation) * 60 * Pacing.CalendarMinutesPerTick;
            while ( firstPoint + 1 < _intelPoints && _intelTimes[firstPoint + 1] <= now ) ++firstPoint;
        }
        var anchor = _intelOrbitFrame > 0 ? fleet.VisualBody( _intelOrbitFrame, interpolation ).Center : default;
        Span<Vector2> intelPath = stackalloc Vector2[_intelPoints - firstPoint];
        for ( int i = 0; i < intelPath.Length; ++i ) {
            var point = _intelPath[i + firstPoint];
            intelPath[i] = MapContacts.Place( point.Offset( anchor.X, anchor.Y, anchor.Z ), scene.Origin, viewProjection, dimensions, out _ );
        }
        if ( intelPath.Length > 0 && inspectedHaul is { OnScreen: true } tracked )
            intelPath[0] = tracked.Pixel;
        else if ( intelPath.Length > 0 && panels.InspectedForeign is { } tracking )
            intelPath[0] = MapContacts.Place( fleet.VisualPosition( tracking.Ship, interpolation ), scene.Origin, viewProjection, dimensions, out _ );
        var haulHits = _view.TrafficShown.AsSpan( 0, _view.TrafficCount );
        haulHits.Clear( );
        var hudFrame = new FlightHudFrame {
            Fleet = fleet, Width = viewport.Width, Height = viewport.Height,
            Selected = selected, SelectionCount = selection.Count, SelectedShips = selection.Ships, SurveyUnit = unit, Planet = _player.Planet,
            Bodies = _view.ScreenBodies.AsSpan( 0, fleet.Bodies.Length ), BodyLabels = _view.BodyLabels, SiteBadges = _view.SiteBadges,
            WaitingDestination = fleet.Frontier && selection.Primary >= 0
                ? _view.WaitingDestination( fleet, unit ?? new( fleet.SquadronOf( selection.Primary ), selection.Primary ) ) : null,
            WorldPerPixel = 2 * halfHeight / viewport.Height, TrackedBody = _camera.TrackedBody,
            Beacon = fleet.Frontier ? null : CommandSelection.Project( fleet.Site, scene.Origin, viewProjection, new( viewport.Width, viewport.Height ) ),
            Yard = yardPixel, Sites = _view.ScreenSites.AsSpan( 0, _view.SiteCount ), KuiperLabels = fleet.IsSol ? kuiperLabels : default, Drag = drag,
            Contacts = _view.Contacts.AsSpan( 0, _view.ContactCount ), ContactHits = contactHits,
            InspectedForeign = panels.InspectedForeign, Intel = _intel,
            ContactPath = (panels.Layers & HudLayers.Routes) != 0 ? intelPath : default,
            Hauls = _view.Traffic.AsSpan( 0, _view.TrafficCount ), HaulHits = haulHits, InspectedHaul = inspectedHaul,
            Speed = _player.Speed, Paused = _player.Paused, CampaignTick = _player.Home.Frontier ? _player.Home.Tick : fleet.Tick, Clock = _player.Clock.Sample,
            HostileAlert = _player.Alerts.Banner( Environment.TickCount64 ), OreShort = _player.OreShort,
            Notices = _player.Notices, NoticeNow = Environment.TickCount64,
            Pointer = _input.Mouse is { } cursor ? new Vector2( cursor.X, cursor.Y ) : null, Hover = hover, NavigatorView = _view.Navigator,
            Designer = _player.Designer, Briefing = _player.CurrentBriefing( )
        };
        _hud.Record( frame.Commands, _assets.Hud, hudUpload, hudFrame, _player.Panels, frame.Depth );
    }

    // The turning hull model in the ship designer's preview box.
    private void DrawDesignerPreview( DesktopFrame frame, Scene scene, GpuResource upload ) {
        var viewport = scene.Viewport;
        if ( _player.Panels.CommandTab == CommandTab.Fleet && _player.CurrentBriefing() is null && _player.Panels.Menu is null && !_player.Designer.Dragging ) {
            var box = FleetHud.DesignerPreview( viewport.Width, viewport.Height );
            if ( box.W > 0 ) {
                int role = (int)FleetSimulation.BlueprintRole( _player.Designer.Hull );
                var (center, extent) = _assets.Hulls.Bounds( role );
                float angle = (Environment.TickCount64 % 60000) * (MathF.Tau / 60000);
                var eye = center + extent * new Vector3( 3 * MathF.Sin( angle ), 1.4f, 3 * MathF.Cos( angle ) );
                float size = 2.1f * extent;
                var previewView = Matrix4x4.CreateLookAt( eye, center, Vector3.UnitY );
                var previewCamera = previewView *
                    Matrix4x4.CreateOrthographic( size * Math.Max( 1, box.Z / box.W ), size * Math.Max( 1, box.W / box.Z ), extent, 6 * extent );
                var placement = Matrix4x4.CreateScale( box.Z / viewport.Width, box.W / viewport.Height, 0.00001f ) *
                    Matrix4x4.CreateTranslation( (2*box.X + box.Z)/viewport.Width - 1, 1 - (2*box.Y + box.W)/viewport.Height, 0 );
                uint slot = (uint)(_instances.Length - 1);
                upload.Write<ShipInstance>( [new( Vector2.Zero, -Vector2.UnitY, Vector4.One, new( 0, 0, 1, 1 ) )],
                    (ulong)slot * FleetDraw.InstanceStride );
                FleetDraw.Record( frame.Commands, _assets.Ships, _assets.Hulls[role], upload, 1, previewCamera * placement, slot,
                    viewToward: ViewAxes.Of( previewView ).Toward );
            }
        }
    }
}
