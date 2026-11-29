using System.Numerics;

namespace FleetBattler;

// The last EffectCapacity weapon shots and destruction bursts, kept as a ring so the renderer can draw each one until
// it fades. Combat and piracy write it; the view reads it through FillEffects.
internal sealed class EffectLog( int capacity ) {
    internal const int ShotDuration = 9, BurstDuration = 23;

    private readonly Entry[] _entries = new Entry[capacity];
    private int _cursor, _count;

    private readonly record struct Entry( WorldPoint From, WorldPoint To, int Tick, int Faction, bool Burst, EffectStyle Effect );

    internal void Add( WorldPoint from, WorldPoint to, int tick, int faction, bool burst, EffectStyle effect ) {
        _entries[_cursor] = new( from, to, tick, faction, burst, effect );
        _cursor = (_cursor + 1) % _entries.Length;
        _count = Math.Min( _count + 1, _entries.Length );
    }

    // Writes every effect still visible at this tick, oldest slot first, and returns how many it wrote.
    // Positions are written relative to origin, the render origin of the frame drawing them.
    internal int Fill( Span<BattleEffect> output, int tick, WorldPoint origin = default ) {
        int count = 0;
        for ( int i = 0; i < _count && count < output.Length; ++i ) {
            var entry = _entries[i];
            int lifetime = entry.Burst ? BurstDuration : ShotDuration;
            int age = tick - entry.Tick;
            if ( age >= lifetime ) continue;
            Vector2 from = entry.From - origin, to = entry.To - origin;
            output[count++] = new( new Vector4( from.X, from.Y, to.X, to.Y ),
                new Vector4( (float)age / lifetime, entry.Faction, entry.Burst ? 1 : 0, (float)entry.Effect ) );
        }
        return count;
    }
}
