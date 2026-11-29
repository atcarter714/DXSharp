using System.Numerics;

namespace FleetBattler;

// A uniform grid reaching 1.4 navigation radii from the origin that buckets ships by position, so separation and target search only look
// at nearby cells. Each cell holds a linked list threaded through Next. Cells on the outer ring are never filled:
// positions clamp to the inner cells, so a 3x3 neighbourhood around any cell stays in bounds.
internal sealed class SpatialGrid {
    private readonly Dictionary<long, int> _heads;
    private readonly int[] _next;
    private readonly float _offset;

    internal SpatialGrid( int capacity, float navigationRadius, float cellSize ) {
        CellSize = cellSize;
        Side = (int)MathF.Ceiling( 2.8f * navigationRadius / cellSize ) + 3;
        _offset = navigationRadius * 1.4f;
        _heads = new( capacity );
        _next = new int[capacity];
    }

    internal float CellSize { get; }
    internal int Side { get; }

    internal (int X, int Y) Cell( WorldPoint position ) =>
        (Math.Clamp( (int)((position.X + _offset) / CellSize ), 1, Side - 2 ),
         Math.Clamp( (int)((position.Y + _offset) / CellSize ), 1, Side - 2 ));

    internal void Clear( ) => _heads.Clear( );

    // Pushes an entry onto the front of its cell's list. Insert in descending order to read each cell ascending.
    internal void Insert( int entry, WorldPoint position ) {
        var cell = Cell( position );
        long index = (long)cell.Y * Side + cell.X;
        _next[entry] = _heads.GetValueOrDefault( index, -1 );
        _heads[index] = entry;
    }

    // The first entry in a cell, or -1 when it is empty.
    internal int First( int x, int y ) => _heads.GetValueOrDefault( (long)y * Side + x, -1 );

    // The entry after this one in its cell, or -1 at the end.
    internal int Next( int entry ) => _next[entry];
}
