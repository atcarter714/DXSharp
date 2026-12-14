using System.Numerics;

namespace FleetBattler;

// The matrices and extents one frame draws with.
//
// The matrices look at the scene from Origin, the view's focus held in doubles: a world point p is drawn at the float
// offset p - Origin, which stays small and exact wherever in the system the camera is. Far from the Sun a float steps
// several pixels at close zoom, so narrowing absolute positions would make ships, moons and the view itself shake.
// AbsoluteViewProjection takes absolute float positions instead, for content the GPU simulates in world coordinates.
//
// World X and Y are the system's plane and Z its height; the matrices see the plane as their x and z and height as y, so a
// drawn point is (x, height, y) from Origin.
internal readonly record struct CameraFrame( float HalfHeight, float EyeDistance, Matrix4x4 View, Matrix4x4 Projection,
    Matrix4x4 ViewProjection, Matrix4x4 InverseViewProjection, WorldPoint Origin, float Far ) {
    internal Matrix4x4 AbsoluteViewProjection =>
        Matrix4x4.CreateTranslation( -(float)Origin.X, -(float)Origin.Z, -(float)Origin.Y ) * ViewProjection;

    // A world point as the matrices see it: its place in the plane, and its height.
    internal Vector2 Local( WorldPoint point ) => point - Origin;
    internal float Height( WorldPoint point ) => (float)(point.Z - Origin.Z);
}

// The system view's camera: what it looks at and follows, the targets input sets, and the smoothed values each frame
// draws. It reads the simulation and never changes it, and it knows nothing of windows or input devices, so the
// presentation layer turns keys and mouse moves into these calls and tests can drive it directly.
//
// Targets (Focus, Zoom, Tilt, Yaw) move at once; the View values glide toward them in Update.
internal sealed class SystemCamera {
    internal WorldPoint Focus { get; private set; }
    internal float Zoom { get; set; }
    internal float Tilt { get; private set; }
    internal float Yaw { get; private set; }

    internal WorldPoint ViewFocus { get; private set; }
    internal float ViewZoom { get; private set; }
    internal float ViewTilt { get; private set; }
    internal float ViewYaw { get; private set; }
    internal float ViewLift { get; private set; }

    // Body the camera follows, or -1.
    internal int TrackedBody { get; private set; } = -1;
    internal FleetSelection? TrackedUnit { get; private set; }
    private bool _inspectUnit;
    private bool _zoomingAtCursor;
    internal bool Tracking => TrackedBody >= 0 || TrackedUnit is not null;

    // The body a followed unit's view is held on while its orbit fits on screen, or -1 while the view follows the unit.
    internal int FollowAnchor { get; private set; } = -1;

    internal SystemCamera( FleetSimulation fleet ) => Reset( fleet );

    internal static float ClosestZoom( FleetSimulation fleet ) => fleet.TrueScale ? SolarCatalog.Scale.ClosestZoom : 0.045f;

    internal static float OverviewZoom( FleetSimulation fleet ) =>
        fleet.TrueScale ? fleet.NavigationRadius / fleet.BoardRadius * .88f : fleet.Frontier ? 2.8f : 2.5f;

    // Sol opens on the homeworld framed with its moon, which at true scale is a few hundred thousand km across.
    internal static float DefaultZoom( FleetSimulation fleet ) =>
        fleet.TrueScale ? SystemNavigator.FrameZoom( fleet, FleetSimulation.Homeworld ) : 0.85f;

    // Home view: the homeworld in the solar system, the board's center elsewhere, with nothing gliding.
    internal void Reset( FleetSimulation fleet ) {
        Zoom = DefaultZoom( fleet );
        Yaw = 0;
        Tilt = CameraLimits.Current.TiltDefault;
        Focus = fleet.TrueScale ? fleet.Bodies[FleetSimulation.Homeworld].Center : default;
        ViewFocus = Focus;
        ViewZoom = Zoom;
        ViewTilt = Tilt;
        ViewYaw = Yaw;
        TrackedBody = fleet.TrueScale ? FleetSimulation.Homeworld : -1;
        TrackedUnit = null;
        _inspectUnit = false;
        _zoomingAtCursor = false;
        ViewLift = 0;
    }

    internal void TrackBody( FleetSimulation fleet, int body, float interpolation ) {
        TrackedBody = body;
        TrackedUnit = null;
        _inspectUnit = false;
        _zoomingAtCursor = false;
        Focus = fleet.VisualBody( body, interpolation ).Center;
    }

    // Follow a body and frame it with its moons.
    internal void FocusBody( FleetSimulation fleet, int body, float interpolation ) {
        TrackBody( fleet, body, interpolation );
        Zoom = Math.Clamp( SystemNavigator.FrameZoom( fleet, body ), ClosestZoom( fleet ), OverviewZoom( fleet ) );
    }

    // Follow a ship or a fleet, closing in if the view is wide. A unit parked in orbit is framed with the body it
    // circles, wide enough that its whole orbit is in view, so the camera can hold the body steady.
    internal void TrackUnit( FleetSimulation fleet, FleetSelection unit, float interpolation, bool inspect = false ) {
        TrackedBody = -1;
        TrackedUnit = unit;
        _zoomingAtCursor = false;
        _inspectUnit = inspect && fleet.TrueScale;
        FollowAnchor = -1;
        Focus = UnitPosition( fleet, unit, interpolation );
        int parked = FollowBody( fleet, unit );
        float framed = _inspectUnit ? 25 / fleet.BoardRadius : parked >= 0
            ? WorldPoint.Distance( Focus, fleet.VisualBody( parked, interpolation ).Center ) * 1.7f / fleet.BoardRadius
            : MathF.Min( Zoom, .15f );
        Zoom = Math.Clamp( framed, ClosestZoom( fleet ), OverviewZoom( fleet ) );
        if ( _inspectUnit ) {
            ViewFocus = Focus;
            ViewZoom = Zoom;
            ViewLift = 0;
        }
    }

    // The external camera on a ship, pointed at what it attends to (FleetSimulation.CameraSubject): the frame holds the
    // ship low with the subject above it, so a ship in low orbit flies over the body's face and one nearing a world sees
    // its limb rise ahead, and a hostile shares the frame with it. A body too far off to share a frame is shown alone, as
    // through a long lens. Returns whether the ship itself is in the frame; with no subject the view is the plain close-up.
    internal bool Observe( FleetSimulation fleet, FleetSelection unit, int body, int contact, float interpolation ) {
        TrackUnit( fleet, unit, interpolation, inspect: true );
        if ( !_inspectUnit || body < 0 && contact < 0 ) return true;
        var ship = Focus;
        WorldPoint subject;
        float radius = 0;
        if ( contact >= 0 ) subject = fleet.VisualPosition( contact, interpolation );
        else {
            var pose = fleet.VisualBody( body, interpolation );
            (subject, radius) = (pose.Center, pose.Radius);
        }
        var delta = WorldPoint.Delta( subject, ship );
        float planar = MathF.Sqrt( delta.X * delta.X + delta.Y * delta.Y );
        if ( planar > 1e-3f ) Yaw = MathF.Atan2( -delta.X, -delta.Y );
        Tilt = ObserveTilt;
        var (sine, cosine) = MathF.SinCos( ObserveTilt );
        // Heights on screen, in km above the ship: the subject's centre and its near limb.
        float above = planar * sine + delta.Z * cosine, near = above - radius;
        const float margin = 12, closest = 25;
        bool shipShown = contact >= 0 || near <= TelescopeRatio * radius;
        float full;
        if ( !shipShown ) {
            Focus = subject;
            full = radius * 2.6f;
        } else {
            full = contact >= 0 ? MathF.Max( closest, MathF.Abs( above ) + 2 * margin )
                : near <= 0 ? closest : MathF.Max( closest, near * 1.6f + 2 * margin );
            float middle = -margin + full / 2;
            if ( contact >= 0 && above < 0 ) middle = above - margin + full / 2;
            if ( planar > 1e-3f ) Focus = ship.Offset( delta.X / planar * middle / sine, delta.Y / planar * middle / sine, 0 );
        }
        Zoom = Math.Clamp( full / 2 / fleet.BoardRadius, ClosestZoom( fleet ), OverviewZoom( fleet ) );
        (ViewFocus, ViewZoom, ViewLift, ViewTilt, ViewYaw) = (Focus, Zoom, 0, Tilt, Yaw);
        return shipShown;
    }

    // The external camera's tilt above the ship's plane, and how far beyond a body's radius its near limb may be, in
    // radii, before the camera shows the body alone.
    internal const float ObserveTilt = .6f, TelescopeRatio = 2;

    // Stop following and look at a point, kept inside the navigable area.
    internal void LookAt( FleetSimulation fleet, WorldPoint position ) {
        TrackedBody = -1;
        TrackedUnit = null;
        _zoomingAtCursor = false;
        Focus = double.IsFinite( position.X ) && double.IsFinite( position.Y ) && double.IsFinite( position.Z )
            ? position.Clamp( fleet.NavigationRadius )
            : fleet.Bodies[FleetSimulation.Homeworld].Center;
    }

    // Move the focus one step in a screen direction (x right, y down, as the arrow keys give it), scaled to the view.
    internal void Pan( FleetSimulation fleet, Vector2 motion ) {
        var (sine, cosine) = MathF.SinCos( Yaw );
        LookAt( fleet, Focus + new Vector2( cosine * motion.X + sine * motion.Y,
            -sine * motion.X + cosine * motion.Y ) * (0.07f * Zoom * fleet.BoardRadius) );
    }

    // Turn and tilt the view by a mouse drag, within the limits in Content/camera.json.
    internal void Orbit( float dx, float dy ) {
        _zoomingAtCursor = false;
        Yaw = MathF.IEEERemainder( Yaw - dx * 0.006f, MathF.Tau );
        var limits = CameraLimits.Current;
        Tilt = Math.Clamp( Tilt + dy * limits.TiltPerPixel, limits.TiltMin, limits.TiltMax );
    }

    // Zoom by wheel notches. When nothing is followed, the point under the cursor (anchor) stays put on screen.
    internal void ZoomBy( FleetSimulation fleet, float notches, WorldPoint? anchor ) {
        float next = Math.Clamp( Zoom * MathF.Pow( fleet.TrueScale ? 0.8f : 0.85f, notches ), ClosestZoom( fleet ), OverviewZoom( fleet ) );
        if ( !Tracking && anchor is { } point ) {
            if ( next == Zoom ) return;
            if ( fleet.TrueScale ) {
                Focus = (ViewFocus + WorldPoint.Delta( point, ViewFocus ) * (1 - next / MathF.Max( ViewZoom, ViewLift ))).Clamp( fleet.NavigationRadius );
                ViewZoom = MathF.Max( ViewZoom, ViewLift );
                ViewLift = 0;
                _zoomingAtCursor = true;
            } else LookAt( fleet, Focus + (point - Focus) * (1 - next / Zoom) );
        }
        Zoom = next;
    }

    // Follow the tracked body or unit and glide the view toward the targets. seconds is the frame's elapsed time.
    internal void Update( FleetSimulation fleet, float interpolation, float seconds ) {
        float radius = fleet.BoardRadius;
        float blend = 1 - MathF.Exp( -12 * seconds );
        if ( TrackedUnit is { } followed ) {
            bool present = followed.IsShip ? fleet.Alive( followed.Ship ) : followed.Squad < fleet.SquadCount && fleet.ShipCount( followed.Squad ) > 0;
            if ( present ) {
                // Hold on the host through local orbits at any zoom. Follow the ship during the transfer itself.
                int anchor = _inspectUnit ? -1 : FollowBody( fleet, followed );
                var center = anchor >= 0 ? fleet.VisualBody( anchor, interpolation ).Center : UnitPosition( fleet, followed, interpolation );
                // Carry the view with the target, but glide when the anchor switches between the unit and its body.
                if ( anchor == FollowAnchor ) CarryFocus( center );
                FollowAnchor = anchor;
                Focus = center;
            }
            else TrackedUnit = null;
        }
        if ( TrackedBody >= 0 ) {
            var center = fleet.VisualBody( TrackedBody, interpolation ).Center;
            CarryFocus( center );
            Focus = center;
        }
        // Glide toward a new focus a little slower than zoom and tilt, and rise while crossing open space so the
        // start and the destination stay in view, then settle back down as the camera arrives.
        // Blend zoom in log space so a glide from one moon out to the whole solar system moves at an even pace.
        float nextZoom = MathF.Exp( float.Lerp( MathF.Log( ViewZoom ), MathF.Log( Zoom ), blend ) );
        if ( _zoomingAtCursor ) {
            float remaining = Zoom - ViewZoom;
            float amount = MathF.Abs( remaining ) <= Zoom * 1e-5f ? 1 : Math.Clamp( (nextZoom - ViewZoom) / remaining, 0, 1 );
            ViewFocus = WorldPoint.Mix( ViewFocus, Focus, amount );
            if ( amount == 1 ) {
                nextZoom = Zoom;
                _zoomingAtCursor = false;
            }
        } else {
            ViewFocus = WorldPoint.Mix( ViewFocus, Focus, 1 - MathF.Exp( -6 * seconds ) );
            ViewLift = float.Lerp( ViewLift, WorldPoint.Distance( ViewFocus, Focus ) / radius * .7f, blend );
        }
        ViewZoom = nextZoom;
        ViewTilt = float.Lerp( ViewTilt, Tilt, blend );
        ViewYaw += MathF.IEEERemainder( Yaw - ViewYaw, MathF.Tau ) * blend;
    }

    private void CarryFocus( WorldPoint center ) =>
        ViewFocus = ViewFocus.Offset( center.X - Focus.X, center.Y - Focus.Y, center.Z - Focus.Z );

    // The orthographic view of the board plane for a viewport aspect ratio (width over height). A board keeps its whole
    // plane inside the depth range. Sol at true scale (trueScale) is too deep for that: a depth range a few AU deep
    // steps tens of kilometres at a time, coarser than a ship, so its depth range follows the view's size instead.
    internal CameraFrame Frame( FleetSimulation fleet, float aspect, float interpolation ) {
        float minimumEyeDistance = 0;
        if ( fleet.TrueScale ) {
            float width = fleet.BoardRadius * MathF.Max( ViewZoom, ViewLift ) * MathF.Max( aspect, 1 / aspect );
            for ( int i = 0; i < fleet.Bodies.Length; ++i ) {
                var body = fleet.VisualBody( i, interpolation );
                float distance = WorldPoint.Distance( body.Center, ViewFocus );
                // Keep close-up views of a planet and its rings inside both depth planes even when only a limb fits.
                float extent = body.Radius * 2.2f;
                if ( distance <= extent + 2 * width )
                    minimumEyeDistance = MathF.Max( minimumEyeDistance, (distance + extent) * 1.05f );
            }
        }
        return Frame( fleet.BoardRadius, aspect, fleet.TrueScale, minimumEyeDistance );
    }

    internal CameraFrame Frame( float boardRadius, float aspect, bool trueScale = false, float minimumEyeDistance = 0 ) {
        float radius = boardRadius;
        float halfHeight = radius * MathF.Max( ViewZoom, ViewLift ) / MathF.Min( aspect, 1 );
        // The view focus is the render origin, so the matrices look at (0, 0) and every drawn offset stays small.
        var cameraTarget = Vector3.Zero;
        // A tilt may pass below the plane, so the eye looks up at it from the system's north. Exactly edge-on, the eye
        // would look along the plane and never meet it, so the view keeps a sliver of tilt on whichever side it is.
        float tilt = MathF.Abs( ViewTilt ) < EdgeOn ? MathF.CopySign( EdgeOn, ViewTilt ) : ViewTilt;
        var (elevation, horizontal) = MathF.SinCos( tilt );
        var (side, forward) = MathF.SinCos( ViewYaw );
        // Back the eye off as the view widens or flattens, so the plane's near edge stays in front of the eye and a
        // nearly edge-on view of the whole solar system stays inside the depth range.
        float span = 1.2f * halfHeight * MathF.Max( aspect, 1 ) / MathF.Max( MathF.Abs( elevation ), .04f );
        float eyeDistance = trueScale ? MathF.Max( minimumEyeDistance, MathF.Max( span, 4 * halfHeight * MathF.Max( aspect, 1 ) ) )
            : MathF.Max( 1.83f * radius, span );
        float far = trueScale ? 2 * eyeDistance : 2 * eyeDistance + 3.17f * radius;
        var view = Matrix4x4.CreateLookAt( cameraTarget + eyeDistance * new Vector3( side * horizontal, elevation, forward * horizontal ),
            cameraTarget, Vector3.UnitY );
        var projection = Matrix4x4.CreateOrthographic( 2 * halfHeight * aspect, 2 * halfHeight, trueScale ? 0 : 0.1f, far );
        var viewProjection = view * projection;
        Matrix4x4.Invert( viewProjection, out var inverse );
        return new( halfHeight, eyeDistance, view, projection, viewProjection, inverse, ViewFocus, far );
    }

    // The least tilt a frame is drawn at, a quarter of a degree, so a view through edge-on still meets the plane.
    internal const float EdgeOn = MathF.PI / 720;

    internal static WorldPoint UnitPosition( FleetSimulation fleet, FleetSelection unit, float interpolation ) =>
        unit.IsShip ? fleet.VisualPosition( unit.Ship, interpolation ) : fleet.VisualCenter( unit, interpolation );

    private static int FollowBody( FleetSimulation fleet, FleetSelection unit ) =>
        fleet.TrueScale ? fleet.SolFollowBody( unit ) : ParkedBody( fleet, unit );

    // The body a unit sits parked around, or -1 while it flies or outside the campaign.
    internal static int ParkedBody( FleetSimulation fleet, FleetSelection unit ) {
        if ( !fleet.Frontier ) return -1;
        var plan = fleet.Plan( unit );
        return plan.Body >= 0 && plan.Order is FlightOrder.Orbit or FlightOrder.Survey && fleet.RoutePhase( unit ) == NavigationPhase.Parked
            ? plan.Body : -1;
    }
}
