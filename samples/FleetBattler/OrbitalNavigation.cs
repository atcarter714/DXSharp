using System.Numerics;
using DXSharp.Framework.Workloads;

namespace FleetBattler;

internal enum NavigationPhase { Parked, Burn, Coast, Brake, Intercept, Correction, Turnover, GravityAssist, Window, Stranded, Settling, Planning, Approach }

internal sealed partial class FleetSimulation {
    internal readonly record struct Transfer( int Start, int End, WorldPoint From, WorldPoint To, Vector2 Departure,
        Vector2 Arrival, Vector2 Bend, FlybyRoute? Flyby = null ) {
        private const float BurnFraction = 0.30f, CorrectionEnd = 0.56f;
        // The sideways correction that steers around a body spans the whole leg, burns included, so it can clear a planet
        // or the Sun wherever it sits along the route, even one the departure burn would otherwise cross.
        internal const float BendStart = 0, BendWindow = 1;

        // Fraction of Bend applied at t: zero with zero slope and curvature at both ends of the leg, so the leg still
        // starts and ends with the ship's own position and velocity, and one at its middle.
        internal static float BendShape( float t ) {
            float progress = Math.Clamp( (t - BendStart) / BendWindow, 0, 1 );
            float envelope = progress * (1 - progress);
            return 64 * envelope * envelope * envelope;
        }
        // The cruise velocity, scaled by the leg's duration like Departure and Arrival.
        internal Vector2 Cruise => (To - From - (Departure + Arrival) * (BurnFraction * 0.5f)) / (1 - BurnFraction);

        internal float PeakAcceleration( ) {
            float time = (End - Start) * (float)StepSeconds;
            var cruise = Cruise;
            float main = 1.5f * MathF.Max( (cruise - Departure).Length( ), (cruise - Arrival).Length( ) ) / BurnFraction;
            float correction = Bend.Length( ) * 24 / (BendWindow * BendWindow);
            // The correction overlaps the burns, so the two add.
            return (main + correction) / (time * time);
        }

        internal float PoweredDeltaV() {
            float time = (End - Start) * (float)StepSeconds;
            var cruise = Cruise;
            // Four changes in lateral velocity, each bounded by the peak speed of the correction envelope.
            float steering = 14 * Bend.Length() / BendWindow;
            return ((cruise - Departure).Length() + (Arrival - cruise).Length() + steering) / time;
        }

        // Integrate a smoothstep change in velocity. Both thrust and its contribution to velocity are continuous at cutoff.
        private static float BurnTravel( float progress ) => progress * progress * progress * (1 - 0.5f * progress);
        private static float BurnThrottle( float progress ) => 4 * progress * (1 - progress);

        internal WorldPoint Position( float t ) {
            if ( Flyby is { } route ) return route.Position( Start + t * (End - Start) );
            float b = BurnFraction;
            Vector2 cruise = Cruise;
            if ( t <= b ) return From + Departure * t + (cruise - Departure) * (b * BurnTravel( t / b )) + Bend * BendShape( t );
            if ( t >= 1 - b ) {
                float timeLeft = 1 - t;
                return To - Arrival * timeLeft - (cruise - Arrival) * (b * BurnTravel( timeLeft / b )) + Bend * BendShape( t );
            }
            return From + (Departure + cruise) * (b * 0.5f) + cruise * (t - b) + Bend * BendShape( t );
        }

        internal Vector2 Aim( float t, out float throttle ) {
            if ( Flyby is { } route ) return route.Aim( Start + t * (End - Start), out throttle );
            var cruise = Cruise;
            float b = BurnFraction;
            Vector2 departure = cruise - Departure;
            Vector2 brake = Arrival - cruise;
            Vector2 aim;
            if ( t < b ) {
                aim = departure;
                throttle = BurnThrottle( t / b );
            } else if ( t >= 1 - b ) {
                aim = brake;
                throttle = BurnThrottle( (1 - t) / b );
            } else {
                switch ( Phase( t ) ) {
                    case NavigationPhase.Correction:
                        float progress = (t - BendStart) / BendWindow;
                        float envelope = progress * (1 - progress);
                        float correction = 384 * envelope * (1 - 5 * envelope);
                        aim = Bend * correction;
                        throttle = MathF.Abs( correction ) / 24 * 0.36f;
                        break;
                    case NavigationPhase.Coast: aim = cruise; throttle = 0; break;
                    default: aim = brake; throttle = 0; break;
                }
            }
            return aim.LengthSquared( ) > 1e-7f ? Vector2.Normalize( aim ) : Vector2.Zero;
        }

        internal NavigationPhase Phase( float t ) {
            if ( Flyby is { } route ) return route.Phase( Start + t * (End - Start) );
            if ( t < BurnFraction ) return NavigationPhase.Burn;
            if ( t >= 1 - BurnFraction ) return NavigationPhase.Brake;
            if ( Bend != Vector2.Zero ) return NavigationPhase.Correction;
            return t >= CorrectionEnd ? NavigationPhase.Turnover : NavigationPhase.Coast;
        }
    }

    internal float NavigationRadius => TrueScale ? Physical.EdgeAu * AuKm : BoardRadius * (Frontier ? 2.28f : 1);
    internal bool CanReach( FleetSelection unit, int body ) => !RequiresDrive( body ) || DriveUpgrade || !IsPlayerSquad( unit.Squad ) ||
        TrueScale && !(IsSol && body == CelestialSystem.OuterBelt) && Physical.HeliocentricAxis( body ) <= UnpoweredReach( Flight( unit.Squad ).Range );

    // Sol's Kuiper belt marker always needs the drive; elsewhere only distance counts.
    internal bool RequiresDrive( int body ) => TrueScale && (IsSol && body == CelestialSystem.OuterBelt || Physical.HeliocentricAxis( body ) > UnpoweredReach( 1 ));

    // Heliocentric reach in board radii before the drive upgrade, for a hull's range multiplier.
    private static float UnpoweredReach( float range ) => SolarCatalog.Axis( SolarCatalog.Scale.UnpoweredReachAu * range );

    internal bool CanReach( FleetSelection unit, WorldPoint target ) =>
        !Frontier || !IsPlayerSquad( unit.Squad ) ||
        WorldPoint.DistanceSquared( target, _bodyStore.Poses[0].Center ) <= MathF.Pow( TrueScale ? SolarReach( unit ) : BoardRadius * (DriveUpgrade ? 2.04f : 1.26f) * Flight( unit.Squad ).Range, 2 );

    // How far from the star, in km, a player's ships may be sent into open space at true scale: no farther than just
    // inside the chart's edge.
    private float SolarReach( FleetSelection unit ) => AuKm * Flight( unit.Squad ).Range *
        (DriveUpgrade ? Physical.EdgeAu * .96f : MathF.Min( SolarCatalog.Scale.UnpoweredReachAu, Physical.EdgeAu * .96f ));

    internal float RouteProgress( FleetSelection unit ) {
        var leg = EffectiveOrder( unit ).Transfer;
        return leg.End > Tick ? (float)(Tick - leg.Start) / (leg.End - leg.Start) : 1;
    }

    internal int RouteTicks( FleetSelection unit ) => Math.Max( 0, EffectiveOrder( unit ).Transfer.End - Tick );
    internal NavigationPhase RoutePhase( FleetSelection unit ) {
        if ( TrueScale ) return SolRoutePhase( unit );
        var order = EffectiveOrder( unit );
        if ( order.Enemy != 0 ) return NavigationPhase.Intercept;
        var leg = order.Transfer;
        if ( leg.End == 0 ) return NavigationPhase.Parked;
        if ( Tick < leg.Start ) return NavigationPhase.Window;
        float progress = (float)(Tick - leg.Start) / (leg.End - leg.Start);
        return leg.Phase( progress );
    }

    internal WorldPoint? TrackedRouteTarget( FleetSelection unit, float interpolation ) {
        var order = EffectiveOrder( unit );
        if ( Alive( order.Enemy - 1 ) ) return VisualPosition( order.Enemy - 1, interpolation );
        return order.Body > 1 && order.Transfer.End > Tick
            ? order.Service is ServiceOrder.Repair or ServiceOrder.Refit
                ? SitePosition( order.Body - 1, PlanetFacility.Yard, interpolation )
                : VisualBody( order.Body - 1, interpolation ).Center
            : null;
    }

    internal bool CopyRoute( FleetSelection unit, Span<WorldPoint> points, out WorldPoint destination, float interpolation = 1 ) {
        if ( TrueScale ) return SolRoute( unit, points, out destination, interpolation ) == points.Length;
        var order = EffectiveOrder( unit );
        var leg = order.Transfer;
        destination = leg.To;
        if ( points.Length < 2 ) return false;
        var origin = VisualCenter( unit, interpolation );
        int target = order.Enemy - 1;
        if ( Alive( target ) ) {
            float standOff = IsPlayerSquad( unit.Squad ) && WeaponUpgrade ? 12 : 10;
            destination = InterceptPoint( origin, unit.IsShip ? _ships.Velocities[unit.Ship] : SquadVelocity( unit.Squad ),
                VisualPosition( target, interpolation ), _ships.Velocities[target], Flight( unit.Squad ).Cruise, standOff );
            for ( int i = 0; i < points.Length; ++i )
                points[i] = WorldPoint.Mix( origin, destination, (double)i / (points.Length - 1) );
            return true;
        }
        if ( leg.End <= Tick ) return false;
        float start = Math.Clamp( (Tick - 1 + interpolation - leg.Start) / (leg.End - leg.Start), 0, 1 );
        points[0] = origin;
        for ( int i = 1; i < points.Length; ++i )
            points[i] = leg.Position( float.Lerp( start, 1, (float)i / (points.Length - 1) ) );
        return true;
    }

    // The route as drawn. The whole leg is halved, then halved again, until each piece is close to straight: curves come
    // out smooth at any zoom while a straight coast stays one segment. The pieces are fixed fractions of the whole leg,
    // so the points stay put from frame to frame instead of sliding along the curve as the ship advances, which made
    // the drawn route wobble. along receives how far along the leg points[0] sits, so the dashes can stay fixed in
    // space too; it is how far along the leg the first segment would have to start for the second to start where it
    // always does. Returns the number of points, the ship's own position first, or 0 when there is no route.
    internal int SampleRoute( FleetSelection unit, Span<WorldPoint> points, out WorldPoint destination, out float along,
        float interpolation = 1, Span<double> times = default, Span<RouteAnchor> anchors = default ) {
        along = 0;
        if ( TrueScale ) return SolDrawnRoute( unit, points[..Math.Min( points.Length, SolRoutePoints )], times, anchors, out destination, out along, interpolation );
        var order = EffectiveOrder( unit );
        var leg = order.Transfer;
        destination = leg.To;
        if ( points.Length < 2 ) return 0;
        var origin = VisualCenter( unit, interpolation );
        int target = order.Enemy - 1;
        if ( Alive( target ) ) {
            float standOff = IsPlayerSquad( unit.Squad ) && WeaponUpgrade ? 12 : 10;
            destination = InterceptPoint( origin, unit.IsShip ? _ships.Velocities[unit.Ship] : SquadVelocity( unit.Squad ),
                VisualPosition( target, interpolation ), _ships.Velocities[target], Flight( unit.Squad ).Cruise, standOff );
            points[0] = origin;
            points[1] = destination;
            return 2;
        }
        if ( leg.End <= Tick ) return 0;
        float start = Math.Clamp( (Tick - 1 + interpolation - leg.Start) / (leg.End - leg.Start), 0, 1 );
        for ( float tolerance = RouteTolerance; ; tolerance *= 2 ) {
            int count = SubdivideRoute( leg, start, origin, points, tolerance, out along );
            if ( count > 0 ) return count;
        }
    }

    // How far a piece's midpoint may sit off its chord, as a share of the chord: about a degree of turn per point.
    private const float RouteTolerance = 0.002f;
    // Offsets below this are lost in the single-precision arithmetic of a leg's shape and never show on screen.
    private const float RouteFloor = 0.02f;
    private const int RouteMinDepth = 4, RouteMaxDepth = 10;
    // The most segments SampleRoute can produce: every piece halved down to RouteMaxDepth.
    internal const int RouteResolution = 1 << RouteMaxDepth;

    // Walks the halved pieces of the leg in order and keeps the endpoints of those past start. Returns 0 when they do not
    // fit in points, so the caller can try again with a looser tolerance.
    private static int SubdivideRoute( in Transfer leg, float start, WorldPoint origin, Span<WorldPoint> points, float tolerance,
        out float along ) {
        Span<(float T, WorldPoint Point, int Depth)> stack = stackalloc (float, WorldPoint, int)[RouteMaxDepth + 2];
        float from = 0;
        var fromPoint = leg.Position( 0 );
        float travelled = 0;
        along = 0;
        int count = 0, top = 0;
        stack[top++] = (1, leg.Position( 1 ), 0);
        while ( top > 0 ) {
            var (to, toPoint, depth) = stack[top - 1];
            // Pieces behind the ship are split the same way, so the distance along the leg stays the same every frame.
            if ( depth < RouteMaxDepth ) {
                float middle = (from + to) * 0.5f;
                var middlePoint = leg.Position( middle );
                float chord = WorldPoint.Distance( fromPoint, toPoint );
                float offset = Vector2.Distance( middlePoint - fromPoint, (toPoint - fromPoint) * 0.5f );
                if ( depth < RouteMinDepth || offset > tolerance * chord + RouteFloor ) {
                    stack[top - 1] = (to, toPoint, depth + 1);
                    stack[top++] = (middle, middlePoint, depth + 1);
                    continue;
                }
            }
            --top;
            float piece = WorldPoint.Distance( fromPoint, toPoint );
            if ( to > start ) {
                if ( count == 0 ) {
                    // Counted back from this piece's end, so every point after the ship keeps the same distance along
                    // the leg from frame to frame.
                    along = travelled + piece - WorldPoint.Distance( origin, toPoint );
                    points[count++] = origin;
                }
                if ( count == points.Length ) return 0;
                points[count++] = toPoint;
            }
            travelled += piece;
            from = to;
            fromPoint = toPoint;
        }
        return count;
    }

    private void Park( int squadIndex, int host, int tick = -1 ) {
        if ( TrueScale ) {
            ParkSol( squadIndex, host );
            return;
        }
        if ( tick < 0 ) tick = Tick;
        ref var squad = ref _squads[squadIndex];
        var delta = squad.Center - _bodyStore.Poses[host].Center;
        squad.Order = new( ) { Body = (byte)(host + 1), Phase = MathF.Atan2( delta.Y, delta.X ), Radius = MathF.Max( delta.Length( ), OrbitRadius( host, squad.Alive ) ) };
        squad.Order.Phase -= tick * OrbitRate( host, squad.Order.Radius );
        WorldPoint center = Berth( squad.Order, tick, out var tangent );
        squad.Center = squad.Anchor = center;
        squad.Direction = tangent;
        squad.Spin = 0;
        for ( int i = squad.First; i < squad.First + squad.Count; ++i ) {
            _ships.Positions[i] = _ships.PreviousPositions[i] = center + RotateSlot( _ships.Offsets[i], tangent );
            _ships.Headings[i] = _ships.PreviousHeadings[i] = tangent;
            _ships.Spins[i] = 0;
            _ships.Velocities[i] = (Berth( squad.Order, tick + 1, out _ ) - center) / (float)StepSeconds;
        }
    }

    // The share of a hull's acceleration a planned transfer may use, and how many times a leg is stretched to fit it.
    internal const float CourseThrust = 0.85f;
    private const int MaxPlotAttempts = 24;

    private Order PlotTransfer( FleetSelection unit, int host, bool survey, WorldPoint? waypoint = null, Vector2? fixedBerth = null,
        int? departureTick = null, WorldPoint? departurePosition = null, Vector2? departureVelocity = null ) {
        if ( TrueScale ) {
            float parking = fixedBerth?.X ?? (survey && host == 3 ? (float)SolSystem.Radius[host] + 350 : 0);
            return SolOrder( unit, host, survey, waypoint, parking );
        }
        int start = departureTick ?? Tick;
        var from = departurePosition ?? Center( unit );
        var previous = EffectiveOrder( unit );
        if ( departureTick is null && previous.Transfer.Flyby is null && waypoint is null && fixedBerth is null && previous.Body == host + 1 && !previous.Waypoint && (!unit.IsShip || previous.Detached) ) {
            previous.Survey = survey;
            return previous;
        }
        // The only ship of a squad already bound for this host takes over the squad's own course or berth unchanged. A
        // colony ship told to settle from its parking orbit used to plot a fresh leg to the berth it was already at, braking
        // out of its orbit and flying back into it.
        if ( departureTick is null && waypoint is null && fixedBerth is null && unit.IsShip && ShipCount( unit.Squad ) == 1 &&
             previous.Transfer.Flyby is null && previous.Body == host + 1 && !previous.Waypoint ) {
            previous.Survey = survey;
            previous.Detached = true;
            return previous;
        }
        int count = unit.IsShip ? 1 : Math.Max( 1, ShipCount( unit.Squad ) );
        var local = (waypoint ?? from) - _bodyStore.Poses[host].Center;
        float radius = fixedBerth?.X ?? (waypoint is null ? OrbitRadius( host, count ) : MathF.Max( local.Length( ), OrbitRadius( 0, count ) ));
        float distance = waypoint is null ? MathF.Abs( WorldPoint.Distance( from, _bodyStore.Poses[host].Center ) - radius ) : WorldPoint.Distance( from, waypoint.Value );
        distance = PacedDistance( from, waypoint ?? _bodyStore.Poses[host].Center, distance );
        var flight = Flight( unit.Squad );
        // On the campaign calendar the cruise leg of an interplanetary transfer takes weeks to months.
        float cruise = TravelDistance( distance ) / (TrueScale ? flight.Cruise * 0.78f : flight.Cruise) * (FrontierProgression ? Pacing.Table.InSystemTransfer : 1);
        float traverse = (TrueScale ? 3.4f : 2.1f) + cruise;
        var attitude = AttitudeTuning.Current;
        float turn = Steering.HalfTurnSeconds( attitude.SpinRate * flight.TurnRate, attitude.SpinAcceleration * flight.TurnRate );
        // A short hop still needs time to swing out, flip for the brake burn and settle into the orbit's heading.
        int arrival = start + (int)MathF.Ceiling( MathF.Max( traverse, turn * 3.5f ) / (float)StepSeconds );
        var velocity = departureVelocity ?? (unit.IsShip ? _ships.Velocities[unit.Ship] : SquadVelocity( unit.Squad ));
        // A course leaves the drive some headroom, so a ship can still correct drift and work against gravity while it
        // flies the planned burns. A leg that would need more is stretched until it doesn't.
        float maxAcceleration = flight.Acceleration * CourseThrust;
        var order = new Order {
            Body = (byte)(host + 1), Radius = radius, Survey = survey, Detached = unit.IsShip, Waypoint = waypoint is not null
        };
        // The ship joins its new orbit on the side it comes from, so its approach never crosses the host. A first guess is
        // the side facing where it starts: seen from where the host will be across interplanetary space, and within one
        // planet's system measured from the planet, since the ship and the host travel around the Sun together with it.
        // The guess is then refined to the side the cruise actually approaches from, in the host's own frame, which
        // matters most for a fast moon that moves a long way around its planet while the ship is on its way.
        int planet = LocalHost( from );
        bool sameSystem = planet > 0 && LocalHost( _bodyStore.Poses[host].Center ) == planet;
        var startOffset = sameSystem ? from - BodyCenterAt( planet, start ) : default;
        for ( int attempt = 0; ; ++attempt ) {
            var endpoint = BodyCenterAt( host, arrival );
            if ( waypoint is null ) local = sameSystem ? startOffset - (endpoint - BodyCenterAt( planet, arrival )) : from - endpoint;
            order.Phase = fixedBerth?.Y ?? (MathF.Atan2( local.Y, local.X ) - OrbitRate( host, radius ) * arrival);
            var to = Berth( order, arrival, out _ );
            float duration = (arrival - start) * (float)StepSeconds;
            var arrivalVelocity = (Berth( order, arrival + 1, out _ ) - to) / (float)StepSeconds;
            var leg = new Transfer( start, arrival, from, to, velocity * duration, arrivalVelocity * duration, default );
            if ( waypoint is null && fixedBerth is null ) {
                var approach = leg.Cruise - (BodyCenterAt( host, arrival + 1 ) - endpoint) / (float)StepSeconds * duration;
                if ( approach.LengthSquared( ) > 1e-6f ) {
                    order.Phase = MathF.Atan2( -approach.Y, -approach.X ) - OrbitRate( host, radius ) * arrival;
                    to = Berth( order, arrival, out _ );
                    arrivalVelocity = (Berth( order, arrival + 1, out _ ) - to) / (float)StepSeconds;
                    leg = leg with { To = to, Arrival = arrivalVelocity * duration };
                }
            }
            leg = leg with { Bend = AvoidBody( leg, host ) };
            float ratio = leg.PeakAcceleration( ) / maxAcceleration;
            if ( ratio <= 1.04f || attempt == MaxPlotAttempts ) {
                order.Transfer = leg;
                order.Target = to;
                break;
            }
            arrival = start + (int)MathF.Ceiling( (arrival - start) * MathF.Sqrt( ratio ) * 1.04f );
        }
        if ( departureTick is null ) order = DepartureWindow( unit, previous, order, host, survey, waypoint, fixedBerth );
        return order;
    }

    // A ship leaving a parking orbit starts with the orbit's own velocity and burns from there toward its cruise. Leaving
    // from the far side of the planet, that burn would carry it down through the planet; real ships wait for the point in
    // their orbit where they already move the way they mean to go, and burn prograde. So a leg that would cross the body
    // the ship is parked at is plotted again from that point, and the ship keeps flying its orbit until then. The wait is
    // at most one lap of the parking orbit, and shows as a departure window.
    private Order DepartureWindow( FleetSelection unit, Order parked, Order order, int host, bool survey, WorldPoint? waypoint, Vector2? fixedBerth ) {
        var leg = order.Transfer;
        if ( !Frontier || parked.Body == 0 || parked.Transfer.End != 0 || parked.Enemy != 0 || parked.Waypoint || leg.End <= leg.Start ||
             leg.Flyby is not null ) return order;
        int from = parked.Body - 1;
        if ( WorldPoint.Distance( Berth( parked, Tick, out _ ), Center( unit ) ) > 1 || DepartureClear( leg, from ) ) return order;
        float rate = OrbitRate( from, parked.Radius );
        if ( rate <= 0 ) return order;
        // The direction the ship has to go in the frame of the body it leaves.
        var hostVelocity = (BodyCenterAt( from, leg.Start + 1 ) - BodyCenterAt( from, leg.Start )) / (float)StepSeconds;
        var cruise = (leg.To - leg.From) / ((leg.End - leg.Start) * (float)StepSeconds) - hostVelocity;
        if ( cruise.LengthSquared( ) < 1e-8f ) return order;
        // The orbit carries a ship along its tangent (-sin, cos); it moves along the cruise at the phase a quarter turn behind.
        float wanted = MathF.Atan2( cruise.Y, cruise.X ) - MathF.PI / 2;
        float now = parked.Phase + Tick * rate;
        float ahead = (wanted - now) % MathF.Tau;
        if ( ahead < 0 ) ahead += MathF.Tau;
        int window = Tick + Math.Max( 1, (int)MathF.Ceiling( ahead / rate ) );
        var position = Berth( parked, window, out _ );
        var velocity = (Berth( parked, window + 1, out _ ) - position) / (float)StepSeconds;
        var waited = PlotTransfer( unit, host, survey, waypoint, fixedBerth, window, position, velocity );
        waited.HoldBody = parked.Body;
        waited.HoldPhase = parked.Phase;
        waited.HoldRadius = parked.Radius;
        return waited;
    }

    // Whether the first part of a leg stays outside the keep radius of the body it leaves, checked against the body's
    // own motion. Past the first quarter the ship is far from where it started.
    private bool DepartureClear( Transfer leg, int body ) {
        const int Samples = 48;
        const float Reach = 0.25f;
        Span<BodyPose> bodies = stackalloc BodyPose[_bodyStore.Poses.Length];
        int span = leg.End - leg.Start;
        for ( int k = 1; k <= Samples; ++k ) {
            int tick = leg.Start + (int)(Reach * span * k / Samples);
            EvaluateBodies( _ephemerisEpoch + tick, bodies );
            float keep = BodyClearance.KeepRadius( bodies[body].Radius );
            if ( WorldPoint.DistanceSquared( leg.Position( (float)(tick - leg.Start) / span ), bodies[body].Center ) < keep * keep ) return false;
        }
        return true;
    }

    // On the true-scale solar chart, trips past scale.json's travel-sqrt-beyond grow with the square root of distance,
    // so a drive that burns longer covers the outer system in months instead of years. It takes a paced distance (see
    // PacedDistance), measured as if Earth sat at SolarCatalog.PacingEarthOrbit, so a wider earth-orbit spreads the
    // chart without slowing the campaign.
    internal float TravelDistance( float distance ) {
        if ( !TrueScale ) return distance;
        float knee = SolarCatalog.Axis( SolarCatalog.Scale.TravelSqrtBeyondAu ) * PaceRatio * BoardRadius;
        return distance <= knee ? distance : MathF.Sqrt( distance * knee );
    }

    // How much shorter interplanetary distances count for pacing than they are drawn. Moon systems keep their drawn
    // size whatever earth-orbit is, so a hop inside one planet's system keeps its real distance.
    internal float PaceRatio => TrueScale ? MathF.Min( 1, SolarCatalog.PacingEarthOrbit / SolarCatalog.Scale.EarthOrbit ) : 1;

    internal float PacedDistance( WorldPoint from, WorldPoint to, float distance ) => LocalTrip( from, to ) ? distance : distance * PaceRatio;

    internal bool LocalTrip( WorldPoint from, WorldPoint to ) {
        if ( !TrueScale ) return true;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( CatalogBody( body ).Parent != 0 ) continue;
            float reach = Physical.SystemReach( body ) * BoardRadius;
            reach *= reach;
            var center = _bodyStore.Poses[body].Center;
            if ( WorldPoint.DistanceSquared( from, center ) <= reach && WorldPoint.DistanceSquared( to, center ) <= reach ) return true;
        }
        return false;
    }

    // The planet a point is at: the planet orbiting the star whose sphere of influence, or a moon's within it, holds the
    // point. 0 means open space, and every point counts as open space on a board without the true-scale chart.
    internal int LocalHost( WorldPoint position ) {
        if ( !TrueScale ) return 0;
        int host = SolHost( position );
        while ( host != 0 && SolSystem.Parent[host] != 0 ) host = SolSystem.Parent[host];
        return host;
    }

    // Where a player's warship goes when its attack ends. At a planet it takes up orbit there, so it moves on with the
    // planet instead of holding a point the planet leaves behind. In open space it settles into solar orbit where it is.
    private Order ResumeOrbit( FleetSelection unit, WorldPoint position ) {
        if ( TrueScale ) {
            int around = SolHost( position );
            return around > 0 ? PlotTransfer( unit, around, false ) : PlotTransfer( unit, 0, false, position );
        }
        int host = LocalHost( position );
        return host > 0 ? PlotTransfer( unit, host, false ) : PlotTransfer( unit, 0, false, position );
    }

    private Vector2 SquadVelocity( int index ) {
        ref readonly var squad = ref _squads[index];
        Vector2 sum = default;
        for ( int ship = squad.First; ship < squad.First + squad.Count; ++ship )
            if ( Alive( ship ) ) sum += _ships.Velocities[ship];
        return sum / Math.Max( 1, squad.Alive );
    }

    private BodyPose[]? _avoidPoses, _avoidFine;
    private int[]? _avoidTicks, _avoidFineCount;
    private float[]? _avoidSag;
    private int[]? _avoidSteps;

    // Steer a transfer's coast around every body it would cross. The coast is walked in short pieces against the
    // bodies' positions at the same moments, so a planet that moves into the path while the ship is on its way counts
    // too. A body needs its drawn radius plus a margin of clearance, about a standard berth. A body near either end of
    // the route, such as the planet the ship is leaving, the one whose orbit it is joining or a planet beside a
    // waypoint, only needs the narrower keep radius ships steer by (see BodyClearance): the ship starts or ends near it
    // on purpose, but the route still may not cut across it. Such a body is only checked where the bend moves the route
    // by at least NearShape of its full size; nearer either end the ship is close to it by design, and the clearance
    // that every ship flies with keeps it off the surface. A body the ship starts inside the keep radius of is left out,
    // since no bend could clear it.
    //
    // Between two pieces a body is taken to move in a straight line. That is close for a planet, but a moon swings a
    // long way around its planet in one piece, and on its true-scale orbit cuts well inside the straight line. However
    // a body moves, it strays from that line by at most its acceleration times the piece's duration squared over
    // eight, so each body gets that bound. Where a body's bound could hide a crossing, that one piece is walked again
    // in finer steps, just enough to bring the bound under AvoidTolerance; everywhere else the coarse walk stands.
    private Vector2 AvoidBody( Transfer leg, int arrivalBody ) {
        Vector2 chord = leg.To - leg.From;
        float length = chord.Length( );
        if ( length < 1 || leg.End <= leg.Start ) return default;
        Vector2 normal = new( -chord.Y / length, chord.X / length );
        const int Pieces = 28, MaxSteps = 64;
        const float NearShape = 0.2f, AvoidTolerance = 1;
        int span = leg.End - leg.Start;
        int count = _bodyStore.Poses.Length;
        var poses = _avoidPoses ??= new BodyPose[(Pieces + 1) * count];
        var fine = _avoidFine ??= new BodyPose[Pieces * (MaxSteps + 1) * count];
        var fineCount = _avoidFineCount ??= new int[Pieces];
        var ticks = _avoidTicks ??= new int[Pieces + 1];
        var sag = _avoidSag ??= new float[count];
        var steps = _avoidSteps ??= new int[count];
        Span<BodyPose> bodies = stackalloc BodyPose[_bodyStore.Poses.Length];
        Span<bool> endpoint = stackalloc bool[_bodyStore.Poses.Length];
        EvaluateBodies( _ephemerisEpoch + leg.Start, bodies );
        Span<bool> departure = stackalloc bool[_bodyStore.Poses.Length];
        Span<bool> inside = stackalloc bool[_bodyStore.Poses.Length];
        for ( int i = 0; i < bodies.Length; ++i ) {
            float distance = WorldPoint.Distance( bodies[i].Center, leg.From );
            departure[i] = distance < KeepOut( bodies[i].Radius ) * 2.5f;
            inside[i] = distance < SurfaceKeep( bodies[i].Radius );
        }
        // Each body's acceleration, from three poses a few ticks apart, bounds how far it strays from a straight piece.
        // A margin covers an eccentric orbit speeding up later in the trip.
        const int Probe = 4;
        Span<BodyPose> later = stackalloc BodyPose[_bodyStore.Poses.Length];
        Span<BodyPose> last = stackalloc BodyPose[_bodyStore.Poses.Length];
        EvaluateBodies( _ephemerisEpoch + leg.Start + Probe, later );
        EvaluateBodies( _ephemerisEpoch + leg.Start + Probe * 2, last );
        float pieceTicks = span * Transfer.BendWindow / Pieces;
        int fineSteps = 1;
        for ( int i = 0; i < count; ++i ) {
            var second = (last[i].Center - later[i].Center) - (later[i].Center - bodies[i].Center);
            float acceleration = second.Length( ) / (Probe * Probe) * 1.5f;
            sag[i] = acceleration * pieceTicks * pieceTicks / 8;
            steps[i] = Math.Clamp( (int)MathF.Ceiling( MathF.Sqrt( sag[i] / AvoidTolerance ) ), 1, Math.Min( MaxSteps, Math.Max( 1, (int)pieceTicks ) ) );
            fineSteps = Math.Max( fineSteps, steps[i] );
        }
        EvaluateBodies( _ephemerisEpoch + leg.End, bodies );
        for ( int i = 0; i < bodies.Length; ++i ) endpoint[i] = WorldPoint.Distance( bodies[i].Center, leg.To ) < KeepOut( bodies[i].Radius ) * 2.5f;
        // Each row of poses is independent, so the rows go to the work scheduler as one batch job.
        for ( int k = 0; k <= Pieces; ++k ) ticks[k] = CalendarTick( _ephemerisEpoch + leg.Start + (int)(Moment( k ) * span) );
        Scheduler.Run( EphemerisRows( ticks, poses ), Pieces + 1, 8 );
        fineCount.AsSpan( ).Clear( );
        Vector2 bend = default;
        for ( int pass = 0; pass < 5; ++pass ) {
            var trial = leg with { Bend = bend };
            float worst = 0;
            Vector2 away = default;
            var previous = trial.Position( Moment( 0 ) );
            for ( int k = 1; k <= Pieces; ++k ) {
                var position = trial.Position( Moment( k ) );
                float shape = MathF.Max( Transfer.BendShape( Moment( k - 1 ) ), Transfer.BendShape( Moment( k ) ) );
                for ( int i = 0; i < bodies.Length; ++i ) {
                    bool near = endpoint[i] || departure[i];
                    if ( inside[i] || near && shape < NearShape ) continue;
                    float keep = near ? SurfaceKeep( poses[k * count + i].Radius ) : KeepOut( poses[k * count + i].Radius );
                    var offset = Closest( previous, position, poses[(k - 1) * count + i].Center, poses[k * count + i].Center );
                    float reach = keep + (steps[i] > 1 ? sag[i] : 0);
                    if ( offset.LengthSquared( ) >= reach * reach ) continue;
                    if ( steps[i] > 1 ) {
                        // Walk this piece again in finer steps, against the body's poses at each step. Every body
                        // refined here shares one set of rows, as fine as the fastest body needs.
                        int n = fineSteps;
                        var rows = FineRows( k, n );
                        float closest = float.MaxValue;
                        var shipFrom = previous;
                        for ( int j = 1; j <= n; ++j ) {
                            var shipTo = j == n ? position : trial.Position( FineMoment( k, j, n ) );
                            var step = Closest( shipFrom, shipTo, rows[(j - 1) * count + i].Center, rows[j * count + i].Center );
                            if ( step.LengthSquared( ) < closest ) { closest = step.LengthSquared( ); offset = step; }
                            shipFrom = shipTo;
                        }
                        if ( closest >= keep * keep ) continue;
                    }
                    float side = Vector2.Dot( offset, normal );
                    float need = (keep - MathF.Abs( side )) / MathF.Max( shape, 0.2f );
                    if ( need <= worst ) continue;
                    worst = need;
                    // Pass on the side the route already leans toward, or away from the body.
                    away = side > 0 || (side == 0 && Vector2.Dot( bend, normal ) < 0) ? -normal : normal;
                }
                previous = position;
            }
            if ( worst == 0 ) break;
            bend += away * worst * 1.05f;
        }
        return bend;

        // Closest approach over a piece, with the ship and the body both moving in straight lines across it.
        static Vector2 Closest( WorldPoint shipFrom, WorldPoint shipTo, WorldPoint bodyFrom, WorldPoint bodyTo ) {
            var start = bodyFrom - shipFrom;
            var motion = bodyTo - shipTo - start;
            float s = motion.LengthSquared( ) > 1e-6f ? Math.Clamp( -Vector2.Dot( start, motion ) / motion.LengthSquared( ), 0, 1 ) : 0;
            return start + motion * s;
        }

        // The poses at n even steps across piece k, ends included, evaluated once per plot and kept across passes.
        ReadOnlySpan<BodyPose> FineRows( int k, int n ) {
            var rows = fine.AsSpan( (k - 1) * (MaxSteps + 1) * count, (n + 1) * count );
            if ( fineCount[k - 1] == n ) return rows;
            for ( int j = 0; j <= n; ++j ) EvaluateBodies( _ephemerisEpoch + FineTick( k, j, n ), rows.Slice( j * count, count ) );
            fineCount[k - 1] = n;
            return rows;
        }

        int FineTick( int k, int j, int n ) => leg.Start + (int)(float.Lerp( Moment( k - 1 ), Moment( k ), (float)j / n ) * span);
        float FineMoment( int k, int j, int n ) => (float)(FineTick( k, j, n ) - leg.Start) / span;
        static float Moment( int k ) => Transfer.BendStart + Transfer.BendWindow * k / Pieces;
        static float KeepOut( float radius ) => radius * 1.2f + 6;
        static float SurfaceKeep( float radius ) => BodyClearance.KeepRadius( radius );
    }

    private WorldPoint BodyCenterAt( int host, int tick ) {
        Span<BodyPose> bodies = stackalloc BodyPose[_bodyStore.Poses.Length];
        EvaluateBodies( _ephemerisEpoch + tick, bodies );
        return bodies[host].Center;
    }

    // Tactical GM sets an eight-unit/s circular speed at a single hull's standard berth.
    private float GravityParameter( int host ) => 64 * OrbitRadius( host, 1 );

    private Vector2 GravityAt( WorldPoint position ) {
        var acceleration = Vector2.Zero;
        for ( int body = 0; body < _bodyStore.Poses.Length; ++body ) {
            var offset = _bodyStore.Poses[body].Center - position;
            float interior = MathF.Max( _bodyStore.Poses[body].Radius, 1 );
            float distanceSquared = MathF.Max( offset.LengthSquared(), interior * interior );
            acceleration += offset * (GravityParameter( body ) / (distanceSquared * MathF.Sqrt( distanceSquared )));
        }
        return acceleration;
    }

    // The angle an orbit of radius about host turns through in one tick. In Sol that is the true rate on the campaign
    // clock; elsewhere it is the board's own gravity over a board step.
    private float OrbitRate( int host, float radius ) => TrueScale
        ? (float)((SolSeconds( WorldTick + 1 ) - SolSeconds( WorldTick )) * Math.Sqrt( SolSystem.Mu[host] / ((double)radius * radius * radius) ))
        : (float)StepSeconds * MathF.Sqrt( GravityParameter( host ) / (radius * radius * radius) );

    private WorldPoint Berth( Order order, int tick, out Vector2 tangent, bool evaluated = false ) {
        var (sin, cos) = MathF.SinCos( order.Phase + tick * OrbitRate( order.Body - 1, order.Radius ) );
        tangent = new( -sin, cos );
        var host = order.Body - 1;
        return (evaluated ? _bodyStore.Poses[host].Center : BodyCenterAt( host, tick )) + new Vector2( cos, sin ) * order.Radius;
    }

    private WorldPoint Navigate( ref Order order, out Vector2 tangent, out Vector2 aim ) {
        int tick = Tick + 1;
        var leg = order.Transfer;
        if ( tick < leg.Start && order.HoldBody != 0 ) {
            var hold = new Order { Body = order.HoldBody, Phase = order.HoldPhase, Radius = order.HoldRadius };
            var parked = Berth( hold, tick, out tangent, evaluated: true );
            aim = tangent;
            return parked;
        }
        if ( tick < leg.End ) {
            float duration = leg.End - leg.Start;
            float t = (tick - leg.Start) / duration;
            float dt = 1 / duration;
            var position = leg.Position( t );
            Vector2 velocity = leg.Position( t + dt ) - position;
            aim = leg.Aim( t, out _ );
            tangent = velocity.LengthSquared( ) > 1e-8f ? Vector2.Normalize( velocity ) : Vector2.Zero;
            return position;
        }
        order.Transfer = default;
        var berth = Berth( order, tick, out tangent, evaluated: true );
        aim = tangent;
        return berth;
    }
}
