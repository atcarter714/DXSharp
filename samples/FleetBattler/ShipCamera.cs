using System.Numerics;

namespace FleetBattler;

// How a ship's external camera frames its subject.
// Chase: from just behind and above the hull, looking past it at the subject, as a game chase camera does.
// Orbit: the ship circles its body faster than a chase camera can follow, so the camera holds a steady view of the
// whole body from its sunlit side and lets the ship go round it.
internal enum ShipCameraMode { Chase, Orbit }

// What the camera sees this frame. Ship is the hull's centre and Radius its drawn size in km; Heading is the way it
// points in the system's plane. Subject is the body or contact it watches (null for open space), SubjectRadius the
// body's radius (0 for a contact), and Key tells subjects apart so a change of subject is a change of shot.
internal readonly record struct ShipShot( WorldPoint Ship, float Radius, Vector2 Heading, WorldPoint? Subject,
    float SubjectRadius, int Key, WorldPoint Star );

// One frame of the camera: the eye, where it looks, and the matrices to draw with. The matrices are built around the
// eye as the render origin (see CameraFrame), so anything near the camera keeps its float precision at true scale.
internal readonly record struct ShipView( WorldPoint Eye, Quaternion Rotation, float FieldOfView, float Aspect,
    Matrix4x4 View, Matrix4x4 Projection, Matrix4x4 ViewProjection, ShipCameraMode Mode ) {
    internal Vector3 Forward => Vector3.Transform( -Vector3.UnitZ, Rotation );
    internal Vector3 Up => Vector3.Transform( Vector3.UnitY, Rotation );

    // A world point in the matrices' space: the plane is their x and z and height their y.
    internal static Vector3 Render( Vector3 world ) => new( world.X, world.Z, world.Y );
    internal Vector3 Local( WorldPoint point ) => Render( WorldPoint.Delta( point, Eye ) );

    // A body as a screen disc: centre in pixels, radius in pixels and depth, with depth -1 when it is behind the
    // camera or the camera is inside it. The disc's size comes from the angle the sphere fills, so a near world fills
    // the frame the way it would through a real lens.
    internal Vector4 ProjectBody( WorldPoint center, float radius, int width, int height, float minPixels = 0 ) {
        var local = Local( center );
        var clip = Vector4.Transform( new Vector4( local, 1 ), ViewProjection );
        float distance = local.Length( );
        if ( clip.W <= 0 || distance <= radius ) return new( 0, 0, 0, -1 );
        float angle = MathF.Asin( MathF.Min( radius / distance, .996f ) );
        float pixels = MathF.Tan( angle ) / MathF.Tan( FieldOfView / 2 ) * height * .5f;
        return new( (clip.X / clip.W + 1) * width * .5f, (1 - clip.Y / clip.W) * height * .5f,
            radius > 0 ? MathF.Max( pixels, minPixels ) : pixels, clip.Z / clip.W );
    }

    // A direction on the sky (a distant star) in pixels, or null when it is behind the camera or off the frame.
    internal Vector2? ProjectDirection( Vector3 render, int width, int height ) {
        var clip = Vector4.Transform( new Vector4( render, 0 ), ViewProjection );
        if ( clip.W <= 0 ) return null;
        var pixel = new Vector2( (clip.X / clip.W + 1) * width * .5f, (1 - clip.Y / clip.W) * height * .5f );
        return pixel.X < 0 || pixel.Y < 0 || pixel.X >= width || pixel.Y >= height ? null : pixel;
    }

    // Screen pixels per km at a point this far from the eye.
    internal float PixelsPerKm( float distance, int height ) => height * .5f / (MathF.Tan( FieldOfView / 2 ) * MathF.Max( distance, 1e-6f ));

    // True when a body hides the point from the eye: the sight line meets the sphere before it reaches the point.
    internal bool Hides( WorldPoint point, WorldPoint center, float radius ) {
        if ( radius <= 0 ) return false;
        var target = Local( point );
        float reach = target.Length( );
        if ( reach <= 0 ) return false;
        var ray = target / reach;
        var body = Local( center );
        float along = Vector3.Dot( body, ray );
        if ( along <= 0 ) return false;
        float miss = body.LengthSquared( ) - along * along;
        if ( miss >= radius * radius ) return false;
        return along - MathF.Sqrt( radius * radius - miss ) < reach;
    }
}

// The camera on a ship's hull, run by the presentation layer once a frame. It reads the shot and never the simulation,
// so tests drive it with made-up shots. Within one shot it follows the framing through a critically damped spring in
// real time, with its eye kept relative to what it rides on, so it never trails the ship at warp but a sudden turn of
// the hull or its subject reads as a smooth pan, as a stabilised gimbal would give. When the subject or the framing
// changes it eases from where it was over TransitionSeconds, so nothing snaps.
internal sealed class ShipCamera {
    // Chase framing: the eye sits Trail hull radii behind the ship and Lift of that above, so the hull sits low in the
    // frame and the subject ahead. The lens widens from Narrow to Wide as the subject grows.
    internal const float Trail = 4.2f, Lift = .3f;
    internal static readonly float Narrow = 44 * MathF.PI / 180, Wide = 70 * MathF.PI / 180;
    // How fast, in radians a real second, the subject may swing round the ship before the camera stops chasing it and
    // holds a steady view of the body. Leave is lower so the switch does not flicker.
    internal const float OrbitEnter = .5f, OrbitLeave = .22f;
    // The orbit view stands this many orbit radii from the body and frames the orbit with Margin to spare.
    internal const float OrbitStandoff = 2.6f, OrbitMargin = 1.2f;
    internal const float TransitionSeconds = 2f;
    // The spring's time constant within a shot, in real seconds: about how long a sudden change takes to settle.
    internal const float SettleSeconds = .35f;
    internal const float FarKm = 6e9f;

    private int _key = int.MinValue;
    private ShipCameraMode _mode;
    private float _rate;
    private Vector3 _lastDirection;
    private bool _started;
    // The shot being left: its eye from the new shot's anchor, its rotation and its lens, held while the blend runs.
    private Vector3 _fromEye;
    private bool _sweepAroundShip;
    private Quaternion _fromRotation;
    private float _fromFov, _blend = 1;
    private ShipView _last;
    // The spring's state within a shot: the eye from the anchor, the rotation and the lens shown last frame, and how fast
    // each was moving.
    private Vector3 _eye, _eyeRate;
    private Quaternion _rotation = Quaternion.Identity;
    private float _fov, _fovRate;
    private Vector3 _lookRate;

    internal ShipCameraMode Mode => _mode;
    internal float SwingRate => _rate;
    internal bool Blending => _blend < 1;

    internal ShipView Update( in ShipShot shot, float seconds, float aspect, bool keepShipInFrame = false ) {
        seconds = Math.Clamp( seconds, 0, .25f );
        var direction = Direction( shot );
        // How fast the subject swings round the ship as seen on screen. It rises at once and falls slowly, so one
        // quiet frame in a fast orbit does not drop the steady view.
        if ( _started && shot.Key == _key && seconds > 0 ) {
            float swing = MathF.Acos( Math.Clamp( Vector3.Dot( direction, _lastDirection ), -1, 1 ) ) / seconds;
            _rate = swing > _rate ? swing : _rate + (swing - _rate) * MathF.Min( 1, seconds * 1.5f );
        } else _rate = 0;
        _lastDirection = direction;
        var mode = !keepShipInFrame && shot.Subject is not null && shot.SubjectRadius > 0 &&
                   (_rate > OrbitEnter || _mode == ShipCameraMode.Orbit && shot.Key == _key && _rate > OrbitLeave)
            ? ShipCameraMode.Orbit : ShipCameraMode.Chase;
        var anchor = mode == ShipCameraMode.Orbit ? shot.Subject!.Value : shot.Ship;
        var (eye, rotation, fov) = mode == ShipCameraMode.Orbit ? OrbitPose( shot ) : ChasePose( shot, direction );
        if ( !_started ) _blend = 1;
        else if ( shot.Key != _key || mode != _mode ) {
            // A new shot starts from exactly what the last frame showed.
            _sweepAroundShip = _mode == ShipCameraMode.Chase && mode == ShipCameraMode.Chase;
            _fromEye = _sweepAroundShip ? _eye : ShipView.Render( WorldPoint.Delta( _last.Eye, anchor ) );
            _fromRotation = _last.Rotation;
            _fromFov = _last.FieldOfView;
            _blend = 0;
        }
        if ( _blend < 1 ) {
            _blend = MathF.Min( 1, _blend + seconds / TransitionSeconds );
            // Smootherstep: no jolt at either end of the move.
            float t = _blend * _blend * _blend * (_blend * (_blend * 6 - 15) + 10);
            if ( _sweepAroundShip ) {
                var from = new Vector3( _fromEye.X, 0, _fromEye.Z );
                var to = new Vector3( eye.X, 0, eye.Z );
                float turn = MathF.Atan2( Vector3.Cross( from, to ).Y, Vector3.Dot( from, to ) );
                var sweep = Quaternion.CreateFromAxisAngle( Vector3.UnitY, turn * t );
                var fullSweep = Quaternion.CreateFromAxisAngle( Vector3.UnitY, turn );
                eye = Vector3.Transform( Vector3.Lerp( _fromEye, Vector3.Transform( eye, Quaternion.Inverse( fullSweep ) ), t ), sweep );
                var unswept = Quaternion.Concatenate( rotation, Quaternion.Inverse( fullSweep ) );
                rotation = Quaternion.Normalize( Quaternion.Concatenate( Quaternion.Slerp( _fromRotation, unswept, t ), sweep ) );
            } else {
                eye = Vector3.Lerp( _fromEye, eye, t );
                rotation = Quaternion.Normalize( Quaternion.Slerp( _fromRotation, rotation, t ) );
            }
            fov = _fromFov + (fov - _fromFov) * t;
            (_eyeRate, _lookRate, _fovRate) = (Vector3.Zero, Vector3.Zero, 0);
        } else if ( _started && shot.Key == _key && mode == _mode ) {
            eye = Spring( _eye, eye, ref _eyeRate, seconds );
            rotation = SpringRotation( _rotation, rotation, ref _lookRate, seconds );
            fov = Spring( _fov, fov, ref _fovRate, seconds );
        }
        if ( keepShipInFrame ) {
            float trail = MathF.Max( shot.Radius, 1e-4f ) * Trail;
            eye = Vector3.Transform( new Vector3( 0, trail * Lift, trail ), rotation );
        }
        (_eye, _rotation, _fov) = (eye, rotation, fov);
        _key = shot.Key;
        _mode = mode;
        _started = true;
        var eyePoint = anchor + new Vector3( eye.X, eye.Z, eye.Y );
        float toShip = WorldPoint.Delta( shot.Ship, eyePoint ).Length( );
        float near = MathF.Max( 1e-4f, MathF.Min( toShip * .2f, shot.Radius * Trail * .2f ) );
        var forward = Vector3.Transform( -Vector3.UnitZ, rotation );
        var up = Vector3.Transform( Vector3.UnitY, rotation );
        var view = Matrix4x4.CreateLookAt( Vector3.Zero, forward, up );
        var projection = Matrix4x4.CreatePerspectiveFieldOfView( fov, aspect, near, FarKm );
        return _last = new( eyePoint, rotation, fov, aspect, view, projection, view * projection, mode );
    }

    // One step of a critically damped spring from value toward target over dt seconds (Game Programming Gems 4, 1.10).
    private static Vector3 Spring( Vector3 value, Vector3 target, ref Vector3 rate, float dt ) {
        float omega = 2 / SettleSeconds, x = omega * dt, decay = 1 / (1 + x + .48f * x * x + .235f * x * x * x);
        var change = value - target;
        var temp = (rate + omega * change) * dt;
        rate = (rate - omega * temp) * decay;
        return target + (change + temp) * decay;
    }

    private static float Spring( float value, float target, ref float rate, float dt ) {
        var rates = new Vector3( rate, 0, 0 );
        float next = Spring( new Vector3( value, 0, 0 ), new Vector3( target, 0, 0 ), ref rates, dt ).X;
        rate = rates.X;
        return next;
    }

    // The same spring on a rotation, run on the small rotation that takes the shown view to the target.
    private static Quaternion SpringRotation( Quaternion value, Quaternion target, ref Vector3 rate, float dt ) {
        if ( Quaternion.Dot( value, target ) < 0 ) target = -target;
        var offset = Quaternion.Normalize( Quaternion.Concatenate( Quaternion.Inverse( target ), value ) );
        float angle = 2 * MathF.Acos( Math.Clamp( offset.W, -1, 1 ) );
        var axis = new Vector3( offset.X, offset.Y, offset.Z );
        var error = axis.LengthSquared( ) > 1e-12f ? Vector3.Normalize( axis ) * angle : Vector3.Zero;
        error = Spring( error, Vector3.Zero, ref rate, dt );
        float left = error.Length( );
        var back = left > 1e-7f ? Quaternion.CreateFromAxisAngle( error / left, left ) : Quaternion.Identity;
        return Quaternion.Normalize( Quaternion.Concatenate( target, back ) );
    }

    // Toward the subject from the ship, or the way the ship points in open space, in render space.
    private static Vector3 Direction( in ShipShot shot ) {
        if ( shot.Subject is { } subject ) {
            var toward = ShipView.Render( WorldPoint.Delta( subject, shot.Ship ) );
            if ( toward.LengthSquared( ) > 1e-12f ) return Vector3.Normalize( toward );
        }
        var heading = new Vector3( shot.Heading.X, 0, shot.Heading.Y );
        return heading.LengthSquared( ) > 1e-12f ? Vector3.Normalize( heading ) : Vector3.UnitX;
    }

    private static (Vector3 Eye, Quaternion Rotation, float Fov) ChasePose( in ShipShot shot, Vector3 direction ) {
        var up = Perpendicular( Vector3.UnitY, direction );
        float trail = MathF.Max( shot.Radius, 1e-4f ) * Trail;
        var eye = -direction * trail + up * (trail * Lift);
        float fov = Narrow;
        var forward = direction;
        if ( shot.Subject is { } subject ) {
            var target = ShipView.Render( WorldPoint.Delta( subject, shot.Ship ) ) - eye;
            float distance = target.Length( );
            if ( distance > 1e-6f ) {
                forward = target / distance;
                // Widen the lens as the subject grows so a near world reads as a world, not a wall.
                float angle = shot.SubjectRadius > 0 ? MathF.Asin( MathF.Min( shot.SubjectRadius / distance, .996f ) ) : 0;
                fov = Math.Clamp( angle * 2.3f, Narrow, Wide );
            }
        }
        return (eye, Look( forward, up ), fov);
    }

    private static (Vector3 Eye, Quaternion Rotation, float Fov) OrbitPose( in ShipShot shot ) {
        var subject = shot.Subject!.Value;
        float orbit = MathF.Max( WorldPoint.Delta( shot.Ship, subject ).Length( ), shot.SubjectRadius * 1.02f );
        // Stand above the orbit on the sunlit side, so the body shows lit and the ship's path shows as a loop.
        var sun = ShipView.Render( WorldPoint.Delta( shot.Star, subject ) );
        sun.Y = 0;
        var day = sun.LengthSquared( ) > 1e-12f ? Vector3.Normalize( sun ) : Vector3.UnitX;
        var vantage = Vector3.Normalize( Vector3.UnitY * .75f + day * .66f );
        float standoff = orbit * OrbitStandoff;
        var forward = -vantage;
        float fov = 2 * MathF.Atan( orbit * OrbitMargin / standoff );
        return (vantage * standoff, Look( forward, Perpendicular( Vector3.UnitY, forward ) ), fov);
    }

    // The part of up square to forward, or another square axis when up lies along it.
    private static Vector3 Perpendicular( Vector3 up, Vector3 forward ) {
        var square = up - forward * Vector3.Dot( up, forward );
        if ( square.LengthSquared( ) < 1e-6f ) square = Vector3.UnitX - forward * forward.X;
        return Vector3.Normalize( square );
    }

    // The rotation that turns the camera's -Z to forward and +Y to up.
    internal static Quaternion Look( Vector3 forward, Vector3 up ) {
        var back = -Vector3.Normalize( forward );
        var right = Vector3.Normalize( Vector3.Cross( up, back ) );
        var trueUp = Vector3.Cross( back, right );
        var basis = new Matrix4x4( right.X, right.Y, right.Z, 0, trueUp.X, trueUp.Y, trueUp.Z, 0, back.X, back.Y, back.Z, 0, 0, 0, 0, 1 );
        return Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( basis ) );
    }

    // A fixed sky of faint stars: a direction in render space and a brightness for each, the same every run.
    internal static readonly (Vector3 Direction, float Brightness)[] Stars = MakeStars( 260 );

    private static (Vector3, float)[] MakeStars( int count ) {
        var stars = new (Vector3, float)[count];
        uint state = 0x9E3779B9;
        float Next( ) {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            return (state & 0xFFFFFF) / 16777216f;
        }
        for ( int i = 0; i < count; ++i ) {
            float z = Next( ) * 2 - 1, angle = Next( ) * MathF.Tau, ring = MathF.Sqrt( 1 - z * z );
            float magnitude = Next( );
            stars[i] = (new( ring * MathF.Cos( angle ), z, ring * MathF.Sin( angle ) ), .18f + .62f * magnitude * magnitude * magnitude);
        }
        return stars;
    }
}

// The simulation side of the ship camera: what a ship's shot is, and which bodies and ships the camera shows.
internal static class ShipFeed {
    // What the camera on this ship watches this frame; meshRadius is the hull model's bounding radius.
    internal static ShipShot Shot( FleetSimulation fleet, FleetSelection unit, float meshRadius, float interpolation ) {
        var (body, contact) = fleet.CameraSubject( unit.Ship );
        WorldPoint? subject = null;
        float subjectRadius = 0;
        if ( body >= 0 ) {
            var pose = fleet.VisualBody( body, interpolation );
            (subject, subjectRadius) = (pose.Center, pose.Radius);
        } else if ( contact >= 0 ) subject = fleet.VisualPosition( contact, interpolation );
        int key = body >= 0 ? body : contact >= 0 ? ContactKey + contact : -1;
        return new( fleet.VisualPosition( unit.Ship, interpolation ), meshRadius * HullScale( fleet, unit.Squad ),
            fleet.DrawnHeading( unit.Ship, interpolation ), subject, subjectRadius, key, fleet.VisualBody( 0, interpolation ).Center );
    }

    // Keys at and above this are contacts (ship indices); below are bodies.
    internal const int ContactKey = 1 << 16;

    // The hull's drawn scale, as FillInstances sets it.
    internal static float HullScale( FleetSimulation fleet, int squad ) =>
        (fleet.Frontier ? GameCatalog.Hull( fleet.Role( squad ) )?.Scale ?? 1 : 1) * (fleet.TrueScale ? SolarCatalog.Scale.ShipSize : 1);

    // Bodies the camera can show: every one but the star (drawn with the sky) and a compact system's belt.
    internal static bool Shows( FleetSimulation fleet, int body ) => body > 0 && (fleet.IsSol || body != CelestialSystem.OuterBelt);

    // Packs the ships the camera can see to the front of each role's run, updating counts, and returns how many are
    // left. A ship goes when a world stands between it and the eye. Ships far off are drawn a few pixels across, so a
    // contact or the ship itself in a wide orbit view still shows as a hull and not nothing.
    internal static int KeepVisible( Span<ShipInstance> instances, Span<int> counts, FleetSimulation fleet, in ShipView view,
        ReadOnlySpan<float> meshRadii, float interpolation, int height ) {
        int read = 0, write = 0;
        for ( int role = 0; role < counts.Length; ++role ) {
            int end = read + counts[role], first = write;
            float meshRadius = role < meshRadii.Length ? meshRadii[role] : 1;
            for ( ; read < end; ++read ) {
                var instance = instances[read];
                var point = view.Eye + new Vector3( instance.Center.X, instance.Center.Y, instance.Place.X );
                if ( Hidden( fleet, view, point, interpolation ) ) continue;
                bool own = instance.Motion.W >= 2;
                float reach = new Vector3( instance.Center, instance.Place.X ).Length( );
                float least = (own ? 3f : 1.5f) / (meshRadius * view.PixelsPerKm( reach, height ));
                if ( instance.Motion.Z < least ) instance = instance with { Motion = instance.Motion with { Z = least } };
                instances[write++] = instance;
            }
            counts[role] = write - first;
        }
        return write;
    }

    internal static bool Hidden( FleetSimulation fleet, in ShipView view, WorldPoint point, float interpolation ) {
        for ( int i = 0; i < fleet.Bodies.Length; ++i ) {
            if ( i > 0 && !Shows( fleet, i ) ) continue;
            var pose = fleet.VisualBody( i, interpolation );
            if ( view.Hides( point, pose.Center, pose.Radius ) ) return true;
        }
        return false;
    }
}
