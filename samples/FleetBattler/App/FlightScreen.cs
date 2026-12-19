using System.Diagnostics;
using DXSharp.Framework.Desktop;

namespace FleetBattler;

// The flight screen: advances the simulation clock, turns campaign events into briefings, raises alerts, then draws the
// galaxy chart or hands the frame to SystemView for the system the player is in.
internal sealed class FlightScreen : IAppScreen {
    private static readonly TimeSpan SimulationBudget = TimeSpan.FromMilliseconds( 6 );
    private readonly PlayerState _player;
    private readonly FrameView _view;
    private readonly FleetHud _hud;
    private readonly SceneAssets _assets;
    private readonly InputRouter _input;
    private readonly SystemView _system;

    // Systems drawn and whether the chart was shown, for the view qualification's coverage check.
    internal readonly HashSet<int> SystemsVisited = [];
    internal bool SawGalaxy { get; private set; }

    internal FlightScreen( PlayerState player, FrameView view, FleetHud hud, SceneAssets assets, InputRouter input, SystemView system ) {
        _player = player;
        _view = view;
        _hud = hud;
        _assets = assets;
        _input = input;
        _system = system;
    }

    private readonly bool _profile = Environment.GetEnvironmentVariable( "FLEET_FRAME_PROFILE" ) == "1";
    private readonly double[] _frameTimes = new double[120], _simulationTimes = new double[120], _drawTimes = new double[120];
    private int _profileFrames;
    private long _updateStarted;

    float _elapsed;
    SystemView.Scene _scene;

    public void Update( DesktopFrame frame ) {
        if ( _profile ) _updateStarted = Stopwatch.GetTimestamp( );
        var fleet = _player.Fleet;
        _elapsed = _player.Clock.Advance( _player.Home.Frontier ? _player.Home : fleet, frame.Elapsed.TotalSeconds, _player.Speed,
            _player.Paused || _player.Briefings.Count > 0, _player.Campaign.Advance, SimulationBudget );
        if ( _profile ) {
            _frameTimes[_profileFrames] = frame.Elapsed.TotalMilliseconds;
            _simulationTimes[_profileFrames] = Stopwatch.GetElapsedTime( _updateStarted ).TotalMilliseconds;
        }
        _player.QueueCampaignBriefings( );
        float interpolation = _view.Interpolation = _player.Clock.Interpolation;
        _player.Alerts.Update( );
        if ( _player.Galaxy ) {
            _player.UpdateGalaxyHulls( );
            _player.Selection.Prune( fleet );
            SawGalaxy = true;
            return;
        }
        SystemsVisited.Add( fleet.SystemIndex );
        fleet.AdvanceDrawnAttitude( frame.Elapsed.TotalSeconds, _player.Paused || _player.Briefings.Count > 0 ? 0 : _player.Speed, interpolation );
        _scene = _system.Prepare( frame, interpolation );
    }

    public void Draw( DesktopFrame frame ) {
        if ( _player.Galaxy ) {
            DrawGalaxy( frame );
            return;
        }
        long drawStarted = _profile ? Stopwatch.GetTimestamp( ) : 0;
        _system.Draw( frame, _scene, _elapsed );
        if ( _profile ) {
            _drawTimes[_profileFrames++] = Stopwatch.GetElapsedTime( drawStarted ).TotalMilliseconds;
            if ( _profileFrames == _frameTimes.Length ) {
                Console.WriteLine( $"Frame profile / {_player.Fleet.Count} hulls / {_player.Speed:0.##}x / p95 ms frame {P95( _frameTimes ):F2}, simulation {P95( _simulationTimes ):F2}, render submission {P95( _drawTimes ):F2}" );
                _profileFrames = 0;
            }
        }
    }

    private static double P95( double[] samples ) {
        Array.Sort( samples );
        return samples[(int)(samples.Length * .95) - 1];
    }

    private void DrawGalaxy( DesktopFrame frame ) {
        var fleet = _player.Fleet;
        var selection = _player.Selection;
        var viewport = _view.Viewport;
        var hudUpload = _assets.Uploads[frame.FrameSlotIndex].Hud;
        SpaceDraw.RecordGalaxy( frame.Commands, _assets.Space, _assets.Moon, viewport.Width, viewport.Height, fleet.Frontier, _player.GalaxyView );
        var route = _player.RouteView();
        var hoverHit = _input.Mouse is { } chartCursor && _player.CurrentBriefing() is null ? FleetHud.HitGalaxy( new( chartCursor.X, chartCursor.Y ),
            viewport.Width, viewport.Height, fleet.Frontier, _player.GalaxyHulls, route, _player.GalaxyRoster ? fleet : null, _player.RosterPage, _player.GalaxyView ) : default;
        _hud.RecordGalaxy( frame.Commands, _assets.Hud, hudUpload, fleet.SystemIndex, viewport.Width, viewport.Height,
            fleet.Frontier, _player.Home.AstrometryUpgrade, _player.GalaxyHulls, route, _player.Home.Frontier ? _player.Home.Tick : fleet.Tick, _player.Speed, _player.Paused, _player.CurrentBriefing( ), _player.GalaxyRoster ? fleet : null, selection, _player.RosterPage, _player.Campaign.Transfers, _player.Notices, Environment.TickCount64, _player.Campaign, _player.GalaxyView, hoverHit.Action == GalaxyAction.Star ? hoverHit.System : -1, _player.Clock.Sample );
    }
}
