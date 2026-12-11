namespace DXSharp.Graphics;

/// <summary>D3D12 dispatch dimensions in thread groups.</summary>
public readonly record struct DispatchGrid( uint X, uint Y = 1, uint Z = 1 ) {
    /// <summary>Validates each dimension against the D3D12 dispatch limit.</summary>
    public void Validate( ) {
        if ( X is 0 or > 65_535 ) throw new ArgumentOutOfRangeException( nameof(X) );
        if ( Y is 0 or > 65_535 ) throw new ArgumentOutOfRangeException( nameof(Y) );
        if ( Z is 0 or > 65_535 ) throw new ArgumentOutOfRangeException( nameof(Z) );
    }

    /// <summary>Rounds element dimensions up to complete thread groups. Kernels must guard tail threads.</summary>
    public static DispatchGrid ForElements( uint x, uint y, uint z, uint threadsX, uint threadsY = 1, uint threadsZ = 1 ) {
        if ( threadsX is 0 or > 1024 || threadsY is 0 or > 1024 || threadsZ is 0 or > 64 ||
            (ulong)threadsX * threadsY * threadsZ > 1024 ) throw new ArgumentException( "Invalid compute thread-group shape." );
        static uint Round( uint n, uint t ) => n == 0 ? 0 : 1 + (n - 1) / t;
        var grid = new DispatchGrid( Round(x, threadsX), Round(y, threadsY), Round(z, threadsZ) );
        grid.Validate( ); return grid;
    }
}
