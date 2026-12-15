namespace FleetBattler;

internal readonly record struct FoodFreightObservation( int Stock, int WeeksOfSupply, bool HasAccount, bool NeedsRoute );
internal readonly record struct FoodFreightMission( int Origin, int Destination );

static class FreighterPolicy {
    // Earth is the preferred exporter when available. Elsewhere use the largest existing account.
    // Keep the first body on a tie, for deterministic dispatch across campaigns and replays.
    internal static FoodFreightMission? Choose( ReadOnlySpan<FoodFreightObservation> worlds, int exporter, int maxWeeks ) {
        int origin = exporter;
        if ( origin < 0 ) {
            for ( int body = 1; body < worlds.Length; ++body )
                if ( worlds[body].HasAccount && (origin < 0 || worlds[body].Stock > worlds[origin].Stock) ) origin = body;
        }
        if ( origin < 0 ) return null;
        int destination = -1, weeks = maxWeeks + 1;
        for ( int body = 1; body < worlds.Length; ++body ) {
            var world = worlds[body];
            if ( body == origin || !world.NeedsRoute || world.WeeksOfSupply >= weeks ) continue;
            destination = body;
            weeks = world.WeeksOfSupply;
        }
        return destination < 0 ? null : new( origin, destination );
    }
}
