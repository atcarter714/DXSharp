using DXSharp.Framework.Desktop;

namespace FleetBattler;

// The research archive opened from the title menu: the research station with no campaign behind it.
internal sealed class ArchiveScreen( ResearchDesk archive, FleetHud hud, SceneAssets assets, FrameView view ) : IAppScreen {
    public void Draw( DesktopFrame frame ) =>
        hud.ResearchStation( archive, null, view.Viewport.Width, view.Viewport.Height, frame.Commands, assets.Hud,
            assets.Uploads[frame.FrameSlotIndex].Hud );
}
