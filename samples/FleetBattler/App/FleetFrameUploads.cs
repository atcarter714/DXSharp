using DXSharp.Graphics;

namespace FleetBattler;

// Each host frame slot owns the CPU-written streams until the host retires that slot's GPU submission.
// The map and ship feed have distinct streams because both can be recorded into the same submission.
sealed class FleetFrameUploads : IDisposable {
    readonly Slot[] _slots;

    internal FleetFrameUploads( GraphicsDevice device, int count, ulong instanceBytes ) {
        _slots = new Slot[count];
        try {
            for ( int slot = 0; slot < count; ++slot ) _slots[slot] = new( device, instanceBytes );
        } catch {
            Dispose( );
            throw;
        }
    }

    internal int Count => _slots.Length;
    internal Slot this[int slot] => _slots[slot];

    public void Dispose( ) {
        for ( int i = _slots.Length - 1; i >= 0; --i ) _slots[i]?.Dispose( );
    }

    internal sealed class Slot : IDisposable {
        internal readonly GpuResource Ships, Hud, Effects, ObservationShips, ObservationHud;

        internal Slot( GraphicsDevice device, ulong instanceBytes ) {
            try {
                Ships = device.CreateBuffer( instanceBytes, BufferMemory.Upload );
                Hud = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );
                Effects = device.CreateBuffer( SystemView.EffectSlots * BattleDraw.EffectStride, BufferMemory.Upload );
                ObservationShips = device.CreateBuffer( instanceBytes, BufferMemory.Upload );
                ObservationHud = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );
            } catch {
                Dispose( );
                throw;
            }
        }

        public void Dispose( ) {
            ObservationHud?.Dispose( );
            ObservationShips?.Dispose( );
            Effects?.Dispose( );
            Hud?.Dispose( );
            Ships?.Dispose( );
        }
    }
}
