using System.Numerics;

namespace FleetBattler;

// The HUD's colours. The faction accents (cyan, amber) live with SpaceDraw because the scene uses them too.
internal static class HudTheme {
    internal static readonly Vector4 Panel = new( 0.025f, 0.049f, 0.083f, 1 );
    internal static readonly Vector4 Well = new( 0.066f, 0.125f, 0.19f, 1 );
    internal static readonly Vector4 Active = new( 0.093f, 0.23f, 0.32f, 1 );
    internal static readonly Vector4 Disabled = new( 0.52f, 0.63f, 0.73f, 1 );
    internal static readonly Vector4 Label = new( 0.65f, 0.76f, 0.87f, 1 );
    internal static readonly Vector4 White = new( 0.94f, 0.97f, 1.0f, 1 );
}
