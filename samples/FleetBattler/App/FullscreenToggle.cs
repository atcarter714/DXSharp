namespace FleetBattler;

// Switches the game window between its windowed bounds and borderless fullscreen on its current screen.
internal sealed class FullscreenToggle {
    private Rectangle _bounds;
    private FormWindowState _state;
    private FormBorderStyle _border;
    internal bool Active { get; private set; }

    internal void Toggle( Form window ) {
        if ( Active ) {
            window.FormBorderStyle = _border;
            window.Bounds = _bounds;
            window.WindowState = _state;
            Active = false;
        } else {
            _state = window.WindowState;
            _bounds = _state == FormWindowState.Normal ? window.Bounds : window.RestoreBounds;
            _border = window.FormBorderStyle;
            var screen = Screen.FromControl( window ).Bounds;
            window.WindowState = FormWindowState.Normal;
            window.FormBorderStyle = FormBorderStyle.None;
            window.Bounds = screen;
            Active = true;
        }
    }
}
