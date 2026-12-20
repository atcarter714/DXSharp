using System.Numerics;

namespace FleetBattler;

// Keep the forecast in world space and sample it at a bounded rate. Each frame only trims flown points and
// projects the remaining path. A rendezvous marker is separate from the trajectory the pilot actually predicted.
internal sealed class SolarRoutePreview {
    private readonly WorldPoint[] _points = new WorldPoint[FleetSimulation.SolRoutePoints];
    private readonly double[] _times = new double[FleetSimulation.SolRoutePoints];
    private readonly RouteAnchor[] _anchors = new RouteAnchor[FleetSimulation.SolRoutePoints];
    private FleetSimulation? _fleet;
    private FleetSelection _unit;
    private FlightOrder _order;
    private NavigationPhase _phase;
    private int _body, _target, _count;
    private WorldPoint _destination;
    private long _refreshAfter;
    private double _forecastAt, _sampledAt;

    internal int Fill( FleetSimulation fleet, FleetSelection unit, CameraFrame camera, Vector2 viewport, float interpolation,
        Span<BattleEffect> effects ) {
        var plan = fleet.Plan( unit );
        var phase = fleet.RoutePhase( unit );
        if ( phase is NavigationPhase.Window or NavigationPhase.Stranded or NavigationPhase.Parked or NavigationPhase.Planning ) {
            _count = 0;
            return 0;
        }
        long wall = Environment.TickCount64;
        double now = fleet.SolNow - (1 - (double)interpolation) * 60 * Pacing.CalendarMinutesPerTick;
        bool sameOrder = _fleet == fleet && _unit == unit && _body == plan.Body && _target == plan.Target && _order == plan.Order;
        bool burning = fleet.SolRouteBurning( unit );
        bool attack = plan.Order == FlightOrder.Attack;
        if ( !sameOrder || wall >= _refreshAfter && now != _forecastAt &&
             (!burning || _count < 2) || !attack && _phase != phase && wall >= _refreshAfter ) {
            (_fleet, _unit, _body, _target, _order, _phase) = (fleet, unit, plan.Body, plan.Target, plan.Order, phase);
            _count = fleet.SampleRoute( unit, _points, out _destination, out _, interpolation, _times, _anchors );
            _forecastAt = now;
            _sampledAt = fleet.SolNow;
            _refreshAfter = wall + (attack ? 750 : 200);
        }
        if ( _count < 2 ) return 0;
        // Near a planet the route is drawn about the planet as it stood when it was sampled; move it on with the planet
        // to this frame's time, so it rides along with the planet between samples instead of being left behind.
        double since = now - _sampledAt;

        var ship = fleet.VisualCenter( unit, interpolation );
        Vector2 shipPixel = CommandSelection.Project( ship, camera.Origin, camera.ViewProjection, viewport );
        float ring = MathF.Max( SpaceDraw.SelectionRingPixels, SpaceDraw.SelectionRadius( fleet, unit ) * viewport.Y / (2 * camera.HalfHeight) ) + 4;
        int count = 0;
        WorldPoint from = ship;
        bool outsideRing = false;
        if ( !attack && camera.HalfHeight < 25_000 && MathF.Abs( shipPixel.X - viewport.X / 2 ) < viewport.X &&
             MathF.Abs( shipPixel.Y - viewport.Y / 2 ) < viewport.Y ) {
            Span<WorldPoint> lead = stackalloc WorldPoint[8];
            double duration = fleet.SolRouteLead( unit, ship, camera.HalfHeight, lead, _anchors[1].Planet > 0 );
            if ( duration > 0 ) {
                foreach ( var point in lead ) AppendSegment( effects, point );
                now += duration;
            }
        }
        for ( int i = 1; i < _count; ++i ) {
            double time = _times[i];
            if ( !double.IsFinite( time ) ) break;
            if ( time <= now ) continue;
            AppendSegment( effects, fleet.FollowRoute( _points[i], _anchors[i], since ) );
        }
        var destination = fleet.FollowRoute( _destination, _anchors[_count - 1], since );
        effects[count++] = BattleEffect.Between( destination, destination, camera.Origin, new( 0, 0, 4, 0 ) );
        if ( fleet.TrackedRouteTarget( unit, interpolation ) is { } target )
            effects[count++] = BattleEffect.Between( target, target, camera.Origin, new( 0, 0, 8, 0 ) );
        return count;

        void AppendSegment( Span<BattleEffect> output, WorldPoint to ) {
            if ( !outsideRing ) {
                var offset = CommandSelection.Project( to, camera.Origin, camera.ViewProjection, viewport ) - shipPixel;
                float distance = offset.Length( );
                if ( distance <= ring ) return;
                from = WorldPoint.Mix( ship, to, ring / distance );
                outsideRing = true;
            }
            if ( from != to ) output[count++] = BattleEffect.Between( from, to, camera.Origin, new( 0, 0, 2, 0 ) );
            from = to;
        }
    }
}
