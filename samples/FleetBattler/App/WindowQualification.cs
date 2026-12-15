using System.Runtime.InteropServices;
using DXSharp.Framework.Desktop;

namespace FleetBattler;

// The scripted window runs (--audio-test, --menu-test, --resize-test and --view-test). After each presented frame it drives
// the menus, the player and the window the way a person would, and throws when the game does not respond as expected.
// In normal play every check is off and AfterFrame does nothing.
internal sealed class WindowQualification {
    [DllImport( "user32.dll", EntryPoint = "SendMessageW" )]
    private static extern nint SendWindowMessage( nint window, uint message, nuint buttons, nint coordinate );

    private const uint MouseMoveMessage = 0x0200, LeftDownMessage = 0x0201, LeftUpMessage = 0x0202;
    private readonly GameSettings _settings;
    private readonly bool _resizeTest, _viewTest;
    private readonly GameFlow _flow;
    private readonly FleetAudio _audio;
    private readonly FullscreenToggle _display;
    private readonly FleetHud _hud;
    private readonly ResearchDesk _archive;
    private readonly SystemCamera _camera;
    private readonly PlayerState _player;
    private readonly FrameView _view;
    private readonly MenuScreen _menus;
    private readonly RenameDialogs _names;
    private readonly long _audioTestDeadline = Environment.TickCount64 + 35_000;
    private TimeSpan? _pausePosition;

    internal WindowQualification( GameSettings settings, bool resizeTest, bool viewTest, GameFlow flow, FleetAudio audio, FullscreenToggle display,
        FleetHud hud, ResearchDesk archive, SystemCamera camera, PlayerState player, FrameView view, MenuScreen menus, RenameDialogs names ) {
        _settings = settings;
        _resizeTest = resizeTest;
        _viewTest = viewTest;
        _flow = flow;
        _audio = audio;
        _display = display;
        _hud = hud;
        _archive = archive;
        _camera = camera;
        _player = player;
        _view = view;
        _menus = menus;
        _names = names;
    }

    internal void AfterFrame( Form window, DesktopRunResult result ) {
        if ( _settings.AudioTest ) {
            if ( Environment.TickCount64 > _audioTestDeadline )
                throw new InvalidOperationException( $"Music did not advance during {_flow.Screen}." );
            if ( _flow.Screen == GameScreen.MainMenu && _audio.MusicPosition > TimeSpan.FromMilliseconds( 500 ) )
                _menus.Activate( window, MenuAction.Launch );
            else if ( _flow.Screen == GameScreen.Flight && _audio.MusicPosition > TimeSpan.FromMilliseconds( 500 ) ) {
                _pausePosition = _audio.MusicPosition;
                _flow.Back();
            } else if ( _flow.Screen == GameScreen.PauseMenu && _audio.MusicPosition > _pausePosition + TimeSpan.FromMilliseconds( 750 ) ) {
                Console.WriteLine( "PASS: Title music played and the flight soundtrack advanced through pause." );
                window.Close();
            }
        }
        if ( _settings.MenuTest ) {
            switch ( result.Frames ) {
                case 1: _menus.Activate( window, MenuAction.ResearchArchive ); break;
                case 3:
                    if ( _flow.Screen != GameScreen.ResearchArchive || _player.Fleet.Tick != 0 )
                        throw new InvalidOperationException( "Browsing the archive must leave the campaign idle." );
                    if ( _hud.ResearchStation( _archive, null, _view.Viewport.Width, _view.Viewport.Height,
                         click: FleetHud.ResearchBackPixel( _view.Viewport.Width, _view.Viewport.Height ) ) ) _flow.Back();
                    if ( _flow.Screen != GameScreen.MainMenu ) throw new InvalidOperationException( "The archive did not return to the title." );
                    break;
                case 4: _menus.Activate( window, MenuAction.Launch ); break;
                case 7:
                    if ( _flow.Screen != GameScreen.Flight || _player.Scenario?.StartingSites.Length == 0 || !_player.Fleet.StartResearch( ResearchTopic.Industry ) )
                        throw new InvalidOperationException( "The explicit launch did not start a playable campaign." );
                    _flow.Back();
                    break;
                case 8: _menus.Activate( window, MenuAction.Resume ); break;
                case 9:
                    _player.SelectTab( CommandTab.Fleet );
                    _player.Designer.Open( _player.Fleet, HullBlueprint.Corvette );
                    break;
                case 10:
                    if ( _flow.Screen != GameScreen.Flight || _player.Panels.CommandTab != CommandTab.Fleet || _player.Designer.Hull != HullBlueprint.Corvette )
                        throw new InvalidOperationException( "Designer launch failed." );
                    _player.Designer.Click( _player.Fleet, new( DesignerControl.Slot, (int)ModuleSlot.Power ) );
                    _player.Designer.Click( _player.Fleet, new( DesignerControl.Module, 2 ) );
                    _player.Designer.Release( new( DesignerControl.Module, 2 ) );
                    _player.Designer.Click( _player.Fleet, new( DesignerControl.Save ) );
                    if ( _player.Fleet.Blueprint( HullBlueprint.Corvette ).Variant( ModuleSlot.Power ) != 2 )
                        throw new InvalidOperationException( "New reactor fit failed to save." );
                    break;
            }
        }
        if ( _resizeTest && result.Frames == 2 ) window.ClientSize = new( 800, 520 );
        if ( _resizeTest && result.Frames == 4 ) window.ClientSize = new( 710, 575 );
        if ( _viewTest ) {
            if ( result.Frames == 2 ) { _display.Toggle( window ); _player.Enter( 2 ); }
            if ( result.Frames == 4 ) _display.Toggle( window );
            if ( result.Frames == 5 ) {
                _player.Enter( 0 );
                _player.Galaxy = _player.GalaxyRoster = true;
            }
            if ( result.Frames == 6 ) {
                _player.Enter( 0 );
                _player.OpenYard( FleetSimulation.Homeworld );
                if ( !_player.Fleet.QueueShip( FleetSimulation.Homeworld, HullBlueprint.Miner ) )
                    throw new InvalidOperationException( "View qualification could not place the civilian dock order." );
            }
            if ( result.Frames == 7 ) {
                _player.Panels.YardInspector = -1;
                _player.Panels.CommandTab = CommandTab.Hidden;
                float scale = Math.Clamp( MathF.Min( _view.Viewport.Height / 500f, _view.Viewport.Width / 660f ), 0.8f, 2.5f );
                ClickWindow( new( (int)(40 * scale), (int)(114 * scale) ) );
                if ( _player.Selection.Count == 0 )
                    throw new InvalidOperationException( "The Fleet Outliner did not select a fleet." );
                var (start, end) = (new Point( _view.Viewport.Width / 2, _view.Viewport.Height / 3 ),
                    new Point( _view.Viewport.Width / 2 + 24, _view.Viewport.Height / 3 + 24 ));
                SendWindowMessage( window.Handle, LeftDownMessage, 1, EncodePoint( start ) );
                SendWindowMessage( window.Handle, MouseMoveMessage, 1, EncodePoint( end ) );
                SendWindowMessage( window.Handle, LeftUpMessage, 0, EncodePoint( end ) );
                if ( _player.Selection.Count != 0 )
                    throw new InvalidOperationException( "World drag could not replace the Fleet Outliner selection." );
                _player.SelectTab( CommandTab.Research );

                void ClickWindow( Point point ) {
                    SendWindowMessage( window.Handle, LeftDownMessage, 1, EncodePoint( point ) );
                    SendWindowMessage( window.Handle, LeftUpMessage, 0, EncodePoint( point ) );
                }
                static nint EncodePoint( Point point ) => (point.Y << 16) | (point.X & 0xffff);
            }
            if ( result.Frames == 8 ) { _player.SelectTab( CommandTab.Hidden ); _player.Panels.BuildCatalog = true; }
            if ( result.Frames == 9 ) {
                _player.Panels.BuildCatalog = false;
                _player.SelectTab( CommandTab.Fleet );
                _player.Designer.Open( _player.Fleet, HullBlueprint.Frigate );
            }
            if ( result.Frames == 10 ) {
                var scout = new FleetSelection( _player.Fleet.FirstPlayerSquad( ) );
                if ( !_player.Fleet.BeginSurvey( scout, 3 ) )
                    throw new InvalidOperationException( "View qualification could not dispatch the scout." );
                int scanWindow = _player.Fleet.RouteTicks( scout ) + _player.Fleet.Planet( 3 ).SurveyRequired + 2;
                for ( int i = 0; i < scanWindow && !_player.Fleet.HasMerchantOffer; ++i ) _player.Fleet.Step( );
                if ( !_player.Fleet.HasMerchantOffer ) throw new InvalidOperationException( "View qualification did not reach the merchant offer." );
                _player.Panels.Dispatch = _player.Fleet.DispatchCount - 1;
                _player.SelectTab( CommandTab.Events );
            }
            if ( result.Frames == 11 ) {
                _player.SelectTab( CommandTab.Hidden );
                _player.Panels.Menu = new( new( _view.Viewport.Width - 5, _view.Viewport.Height - 5 ), 3 );
            }
            if ( result.Frames == 13 ) {
                _player.Galaxy = true;
                if ( _player.PendingStories.FirstOrDefault( s => s.Id == "receiver-cache" ) is { } cache ) {
                    var remote = _player.Campaign.System( FleetSimulation.Proxima );
                    var scout = new ExpeditionHull( HullRole.Scout, default, 50, 0, 0, FleetStance.Passive, "SURVEYOR" );
                    if ( _player.Campaign.OccupiedSystem( remote.SystemIndex ) is not null ||
                         !remote.Receive( new( remote.SystemIndex, 0, [scout], default ), _player.Home.Tick ) )
                        throw new InvalidOperationException( "Proxima stockpile qualification could not establish the expedition." );
                    var homeStores = (_player.Home.Ore, _player.Home.Energy, _player.Home.Science);
                    _player.QueueCampaignBriefings();
                    var dispatchOffer = _player.Decisions.Single( offer => offer.Text.Title == cache.Briefing.Title );
                    dispatchOffer.Accept!();
                    var cap = _player.Home.ResourceCapacity;
                    var expected = (Math.Min( cap.Ore, homeStores.Ore + _player.Home.Granted( cache.Accept.Stores ).Ore ), Math.Min( cap.Energy, homeStores.Energy + _player.Home.Granted( cache.Accept.Stores ).Energy ),
                        Math.Min( cap.Science, homeStores.Science + _player.Home.Granted( cache.Accept.Stores ).Science ));
                    if ( (remote.Ore, remote.Energy, remote.Science) != expected || (_player.Home.Ore, _player.Home.Energy, _player.Home.Science) != expected )
                        throw new InvalidOperationException( "The expedition cache must credit the faction's shared stores once." );
                }
                _player.Briefings.Enqueue( (new( "EXPEDITION ARRIVED", "PROXIMA / FLIGHT OPERATIONS",
                    "Receiver World is in sensor range.", ContentArt.Receiver, "FOCUS ARRIVAL", "KEEP CURRENT VIEW" ), null, null) );
            }
            if ( result.Frames == 12 ) {
                _player.Panels.Menu = null;
                _player.Panels.BuildCatalog = true;
                _player.Panels.CatalogLayer = SiteLayer.Surface;
                _player.Planet = FleetSimulation.Homeworld;
                _names.Rename( window, forceFleet: false );
                if ( _names.Editor is not { Modal: false, Visible: true } || _player.Paused )
                    throw new InvalidOperationException( "Rename qualification did not open a modeless editor with the simulation running." );
            }
            if ( result.Frames == 14 ) {
                if ( _names.Editor is not { Visible: true } || _player.Paused )
                    throw new InvalidOperationException( "Rendering did not advance with the rename editor open." );
                _names.Editor.Close( );
                _player.Galaxy = false;
                _player.Briefings.Clear();
                _player.Panels.BuildCatalog = false;
                _player.Planet = 0;
                _camera.LookAt( _player.Fleet, _player.Fleet.Bodies[0].Center );
                _camera.Zoom = .28f;
                _camera.Update( _player.Fleet, _view.Interpolation, 4 );
                _player.Paused = true;
            }
            if ( result.Frames == 15 ) {
                var sunLabel = _view.BodyLabels[0];
                var labelCenter = new Point( (int)(sunLabel.X + sunLabel.Z / 2), (int)(sunLabel.Y + sunLabel.W / 2) );
                if ( sunLabel.Z <= 0 || _view.PickBody( _player.Fleet, labelCenter ) != 0 )
                    throw new InvalidOperationException( "The Sun's visible map label must be pickable." );
                if ( _view.Navigator is not { Next: >= 0 } navigator )
                    throw new InvalidOperationException( "The system navigator needs an outward destination." );
                float hudScale = HudCanvas.ScaleFor( _view.Viewport.Width, _view.Viewport.Height );
                int arrowX = (int)(_view.Viewport.Width / 2f + 105 * hudScale);
                int arrowY = (int)(_view.Viewport.Height - 38 * hudScale);
                nint arrow = (arrowY << 16) | (arrowX & 0xffff);
                SendWindowMessage( window.Handle, LeftDownMessage, 1, arrow );
                SendWindowMessage( window.Handle, LeftUpMessage, 0, arrow );
                if ( _camera.TrackedBody != navigator.Next || _player.Planet != navigator.Next )
                    throw new InvalidOperationException( "Navigator arrows must focus and inspect the same world." );
                var pick = new FrameView( 0 );
                int mars = SolarCatalog.Find( "mars" ), deimos = SolarCatalog.Find( "deimos" );
                pick.ScreenBodies[mars] = new( 400, 400, 3, .5f );
                pick.ScreenBodies[deimos] = new( 403, 400, 2, .5f );
                if ( pick.PickBody( _player.Fleet, new Point( 403, 400 ) ) != mars )
                    throw new InvalidOperationException( "A hidden moon overlapping Mars must not intercept a Mars order." );
                var scout = new FleetSelection( _player.Fleet.FirstPlayerSquad( ) );
                _player.Selection.Squadron( _player.Fleet, scout.Squad, SelectionMode.Replace );
                _player.Planet = -1;
                int destination = _player.Fleet.SolHost( _player.Fleet.Center( scout ) ) == FleetSimulation.Homeworld
                    ? 3 : FleetSimulation.Homeworld;
                if ( !_player.Fleet.Orbit( scout, destination ) || _player.Fleet.RouteTicks( scout ) == 0 )
                    throw new InvalidOperationException( "The ship inspection frame needs an active flight preview." );
                _camera.TrackUnit( _player.Fleet, scout, _view.Interpolation, inspect: true );
            }
            if ( result.Frames == 16 ) {
                var scout = new FleetSelection( _player.Fleet.FirstPlayerSquad( ) );
                var center = SystemCamera.UnitPosition( _player.Fleet, scout, _view.Interpolation );
                if ( WorldPoint.Distance( _view.Origin, center ) > .05f )
                    throw new InvalidOperationException( "The ship inspection frame must center on the hull in three dimensions." );
            }
        }
    }

    // Checks that the run as a whole covered what the script set out to cover.
    internal void Finish( int frameSlotsUsed, int frameSlotCount, FlightScreen flight ) {
        if ( _resizeTest && frameSlotsUsed != (1 << frameSlotCount) - 1 )
            throw new InvalidOperationException( "Resize qualification did not exercise every frame slot." );
        if ( _viewTest && (!flight.SawGalaxy || !flight.SystemsVisited.SetEquals( [0, 2] ) || _display.Active) )
            throw new InvalidOperationException( "View qualification did not exercise the galaxy, both systems, and fullscreen restoration." );
    }
}
