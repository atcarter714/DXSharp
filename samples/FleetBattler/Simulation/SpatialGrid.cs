using System.Numerics;

namespace FleetBattler;

// A uniform grid that buckets ships by position, so separation and target search only look at nearby cells. Each cell
// holds a linked list threaded through Next. Cells are keyed in the system's plane; height is left to the distance tests
// that read the cells.
//
// A bounded grid reaches 1.4 navigation radii from the origin, for boards that keep their ships inside that radius. Its
// outer ring is never filled: positions clamp to the inner cells, so a 3x3 neighbourhood around any cell stays in bounds.
// An unbounded grid, for the true-scale solar system, keys cells by their own coordinates and never clamps, so a ship
// out by Neptune buckets like one at Earth. Low and High give the cell range a search may visit in either kind.
internal sealed class SpatialGrid {
    private readonly Dictionary<(long X, long Y), int> _heads;
    private readonly int[] _next;
    private readonly double _offset;
    private readonly bool _bounded;

    internal SpatialGrid( int capacity, float navigationRadius, float cellSize, bool bounded = true ) {
        CellSize = cellSize;
        _bounded = bounded;
        Side = bounded ? (int)MathF.Ceiling( 2.8f * navigationRadius / cellSize ) + 3 : 0;
        _offset = bounded ? navigationRadius * 1.4f : 0;
        _heads = new( capacity );
        _next = new int[capacity];
    }

    internal float CellSize { get; }
    internal int Side { get; }

    // The lowest and highest cell coordinate that holds entries.
    internal long Low => _bounded ? 1 : long.MinValue / 4;
    internal long High => _bounded ? Side - 2 : long.MaxValue / 4;

    internal (long X, long Y) Cell( WorldPoint position ) {
        if ( _bounded )
            return (Math.Clamp( (int)((position.X + _offset) / CellSize ), 1, Side - 2 ),
                    Math.Clamp( (int)((position.Y + _offset) / CellSize ), 1, Side - 2 ));
        return ((long)Math.Floor( position.X / CellSize ), (long)Math.Floor( position.Y / CellSize ));
    }

    internal void Clear( ) => _heads.Clear( );

    // Pushes an entry onto the front of its cell's list. Insert in descending order to read each cell ascending.
    internal void Insert( int entry, WorldPoint position ) {
        var cell = Cell( position );
        _next[entry] = _heads.GetValueOrDefault( cell, -1 );
        _heads[cell] = entry;
    }

    // The first entry in a cell, or -1 when it is empty.
    internal int First( long x, long y ) => _heads.GetValueOrDefault( (x, y), -1 );

    // The entry after this one in its cell, or -1 at the end.
    internal int Next( int entry ) => _next[entry];
}
