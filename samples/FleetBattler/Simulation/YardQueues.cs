namespace FleetBattler;

// Each body's shipyard build queue: up to Limit orders, built front first. ReadyTick is when the front order launches
// (0 while the queue is empty). The rules for what may be queued live in the industry phase; this is the data.
internal sealed class YardQueues {
    internal const int Limit = 4;
    private readonly ShipyardOrder[] _orders;
    private readonly int[] _sizes;
    internal readonly int[] ReadyTick;

    internal YardQueues( int bodies ) {
        _orders = new ShipyardOrder[bodies * Limit];
        _sizes = new int[bodies];
        ReadyTick = new int[bodies];
    }

    internal ReadOnlySpan<ShipyardOrder> this[int body] => _orders.AsSpan( body * Limit, _sizes[body] );
    internal int Size( int body ) => _sizes[body];
    internal bool Full( int body ) => _sizes[body] == Limit;

    internal int Total {
        get {
            int total = 0;
            foreach ( int size in _sizes ) total += size;
            return total;
        }
    }

    // Appends an order and returns its index in the queue.
    internal int Add( int body, in ShipyardOrder order ) {
        int index = _sizes[body]++;
        _orders[body * Limit + index] = order;
        return index;
    }

    // Removes the order at index, shifting the rest forward. The front order's launch restarts from start.
    internal ShipyardOrder Remove( int body, int index, int start ) {
        int offset = body * Limit;
        var removed = _orders[offset + index];
        int size = --_sizes[body];
        _orders.AsSpan( offset + index + 1, size - index ).CopyTo( _orders.AsSpan( offset + index ) );
        if ( index == 0 ) ReadyTick[body] = size == 0 ? 0 : start + _orders[offset].Duration;
        return removed;
    }
}
