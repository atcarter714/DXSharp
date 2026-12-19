using System.Numerics;

namespace FleetBattler;

// Turns window input into menu navigation, player commands and camera moves. It keeps only gesture state (drags, pans
// and double-click tracking). What a key or click changes lives in PlayerState, SystemCamera or GameFlow, and what is
// under the pointer comes from the last FrameView.
internal sealed class InputRouter {
    private readonly GameFlow _flow;
    private readonly FleetAudio _audio;
    private readonly FullscreenToggle _display;
    private readonly FleetHud _hud;
    private readonly ResearchDesk _archive;
    private readonly SystemCamera _camera;
    private readonly PlayerState _player;
    private readonly FrameView _view;
    private readonly MenuScreen _menu;
    private readonly RenameDialogs _names;
    private Form _window = null!;

    private bool _tilting;
    private Point? _panStart, _dragStart;
    private Point _dragEnd, _lastClickPoint;
    private int _lastClickShip = -1, _lastClickBody = -1;
    private long _lastClickTime;
    private SelectionMode _dragMode = SelectionMode.Replace;

    internal InputRouter( GameFlow flow, FleetAudio audio, FullscreenToggle display, FleetHud hud, ResearchDesk archive,
        SystemCamera camera, PlayerState player, FrameView view, MenuScreen menu, RenameDialogs names ) {
        _flow = flow;
        _audio = audio;
        _display = display;
        _hud = hud;
        _archive = archive;
        _camera = camera;
        _player = player;
        _view = view;
        _menu = menu;
        _names = names;
        player.SystemEntered += ( ) => {
            _lastClickShip = -1;
            ResetCamera( );
        };
        player.GalaxyToggled += ( ) => {
            _panStart = _dragStart = null;
            if ( _window is not null ) _window.Capture = false;
        };
    }

    // The pointer over the window, or null when it has left.
    internal Point? Mouse { get; private set; }

    // The selection box being dragged, in pixels.
    internal Vector4? DragBox => _dragStart is { } start && IsDrag( start, _dragEnd ) ? DragRect( start, _dragEnd ) : null;

    // True while a pan or a selection drag is in progress.
    internal bool Gesturing => _panStart is not null || _dragStart is not null;

    internal void Attach( Form window ) {
        _window = window;
        window.KeyDown += OnKeyDown;
        window.MouseDown += OnMouseDown;
        window.MouseLeave += OnMouseLeave;
        window.MouseMove += OnMouseMove;
        window.MouseCaptureChanged += OnMouseCaptureChanged;
        window.MouseUp += OnMouseUp;
        window.MouseWheel += OnMouseWheel;
    }

    internal void ResetCamera( ) {
        _camera.Reset( _player.Fleet );
        _lastClickBody = -1;
    }

    internal static SelectionMode ModifierSelection( ) {
        var mods = Control.ModifierKeys;
        return (mods & Keys.Control) != 0 ? SelectionMode.Toggle
            : (mods & Keys.Shift) != 0 ? SelectionMode.Add : SelectionMode.Replace;
    }

    private void OnKeyDown( object? sender, KeyEventArgs e ) {
        if ( _flow.Screen != GameScreen.Flight ) {
            e.SuppressKeyPress = true;
            if ( e.KeyCode == Keys.Escape ) { _flow.Back(); return; }
            var actions = _flow.Actions;
            if ( actions.IsEmpty ) return;
            if ( e.KeyCode == Keys.Down ) _flow.MoveFocus( 1 );
            if ( e.KeyCode == Keys.Up ) _flow.MoveFocus( -1 );
            if ( e.KeyCode == Keys.Enter ) _menu.Activate( _window, actions[_flow.Focus] );
            if ( actions[_flow.Focus] == MenuAction.Music && e.KeyCode is Keys.Left or Keys.Right )
                _audio.AdjustMusic( e.KeyCode == Keys.Left ? -5 : 5 );
            return;
        }
        if ( e.KeyCode == Keys.Escape && _player.CurrentBriefing( ) is { Later: true } ) {
            e.SuppressKeyPress = true;
            _player.DeferBriefing( );
            return;
        }
        if ( e.KeyCode == Keys.Escape ) {
            e.SuppressKeyPress = true;
            _flow.Back();
            _dragStart = _panStart = null;
            _player.Designer.Release( default );
            _window.Capture = false;
            return;
        }
        if ( _player.Briefings.Count > 0 ) {
            if ( e.KeyCode == Keys.Enter ) _player.ResolveBriefing( accept: true );
            e.SuppressKeyPress = true;
            return;
        }
        switch ( e.KeyCode ) {
            case Keys.F11: _display.Toggle( _window ); break;
            case Keys.G: _player.ToggleGalaxy( ); break;
            case Keys.Home when _player.Galaxy: _player.GalaxyView = GalaxyView.Overview; break;
            case Keys.Home when !_player.Galaxy: ResetCamera( ); break;
            case Keys.End when !_player.Galaxy:
                _camera.TrackBody( _player.Fleet, 0, _view.Interpolation );
                _camera.Zoom = SystemCamera.OverviewZoom( _player.Fleet );
                break;
            case Keys.F2 when e.Control && e.Shift: _names.RenameFaction( _window ); break;
            case Keys.F2 when !_player.Galaxy && _player.Fleet.Frontier && !_player.Fleet.ChartOnly: _names.Rename( _window, e.Control ); break;
            case Keys.F when !_player.Galaxy && e.Shift && _player.Fleet.TrueScale:
                int inspectShip = _player.Selection.Primary;
                if ( inspectShip >= 0 && _player.Fleet.Alive( inspectShip ) )
                    _camera.TrackUnit( _player.Fleet, new( _player.Fleet.SquadronOf( inspectShip ), inspectShip ), _view.Interpolation, inspect: true );
                break;
            case Keys.F when !_player.Galaxy:
                if ( _player.Planet >= 0 ) _camera.FocusBody( _player.Fleet, _player.Planet, _view.Interpolation );
                else if ( _player.Selection.SurveyUnit( _player.Fleet ) is { } focusUnit ) _camera.TrackUnit( _player.Fleet, focusUnit, _view.Interpolation );
                break;
            case Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.W or Keys.A or Keys.S or Keys.D when !_player.Galaxy && !e.Control:
                var motion = e.KeyCode switch {
                    Keys.Left or Keys.A => new Vector2( -1, 0 ), Keys.Right or Keys.D => new Vector2( 1, 0 ),
                    Keys.Up or Keys.W => new Vector2( 0, -1 ), _ => new Vector2( 0, 1 )
                };
                _camera.Pan( _player.Fleet, motion );
                break;
            case Keys.Tab when !_player.Galaxy && !_player.Fleet.ChartOnly && _player.Fleet.Frontier: _player.Command( CommandAction.Toggle ); break;
            case Keys.F4 when !_player.Galaxy && !_player.Fleet.ChartOnly && _player.Fleet.Frontier: _player.Command( CommandAction.Events ); break;
            case Keys.Space: _player.Paused = !_player.Paused; break;
            case Keys.Add or Keys.Oemplus: _player.ChangeSpeed( increase: true ); break;
            case Keys.Subtract or Keys.OemMinus: _player.ChangeSpeed( increase: false ); break;
            case Keys.M: _audio.Toggle( ); break;
            case Keys.R when !_player.Galaxy:
                for ( int ship = 0; ship < _player.Fleet.Count; ++ship )
                    if ( _player.Selection.Ships[ship] && _player.Fleet.Alive( ship ) ) _player.Fleet.Rejoin( new( _player.Fleet.SquadronOf( ship ), ship ) );
                break;
            case Keys.A when !_player.Galaxy && e.Control: _player.Selection.All( _player.Fleet ); break;
            case Keys.E when !_player.Galaxy && !_player.Fleet.ChartOnly: _player.PlanetOrder( PlanetAction.Survey, _player.Planet ); break;
            case Keys.N when !_player.Galaxy && !_player.Fleet.ChartOnly: _player.PlanetOrder( PlanetAction.Mine, _player.Planet ); break;
            case Keys.L when !_player.Galaxy && !_player.Fleet.ChartOnly: _player.PlanetOrder( PlanetAction.Lab, _player.Planet ); break;
            case Keys.T when !_player.Galaxy && !_player.Fleet.ChartOnly: _player.PlanetOrder( PlanetAction.Research, _player.Planet ); break;
            case Keys.I when !_player.Galaxy && !_player.Fleet.ChartOnly: _player.PlanetOrder( PlanetAction.Industry, _player.Planet ); break;
            case Keys.B when !_player.Galaxy && !_player.Fleet.ChartOnly && _player.Fleet.Frontier:
                if ( _player.Fleet.CanOpenYard( _player.Planet ) ) _player.OpenYard( _player.Planet );
                else if ( _player.Fleet.CanOpenYard( _player.Fleet.YardBody ) ) _player.OpenYard( _player.Fleet.YardBody );
                else if ( _player.Fleet.Established ) _player.OpenYard( FleetSimulation.Homeworld );
                break;
            case Keys.B when !_player.Galaxy && !_player.Fleet.ChartOnly: _player.QueueWing( ); break;
            case Keys.Q when !_player.Galaxy && _player.Fleet.Frontier: _player.CycleStance( ); break;
            case Keys.Y when !_player.Galaxy && _player.Fleet.Frontier: _player.Service( ServiceOrder.Repair ); break;
            case Keys.U when !_player.Galaxy && _player.Fleet.Frontier: _player.Service( ServiceOrder.Refit ); break;
            case Keys.V when !_player.Galaxy && _player.Fleet.Frontier: _player.Service( ServiceOrder.Retreat ); break;
            case Keys.J when !_player.Galaxy && _player.Fleet.Frontier: _player.OrganizeFleets( e.Shift ); break;
            default: return;
        }
        e.SuppressKeyPress = true;
    }

    private void OnMouseDown( object? sender, MouseEventArgs e ) {
        if ( _flow.Screen == GameScreen.ResearchArchive ) {
            if ( e.Button == MouseButtons.Left && _hud.ResearchStation( _archive, null, _view.Viewport.Width, _view.Viewport.Height, click: new( e.X, e.Y ) ) )
                _flow.Back();
            return;
        }
        if ( _flow.Screen != GameScreen.Flight ) {
            var actions = _flow.Actions;
            int row = FleetHud.MenuHit( _view.Viewport.Width, _view.Viewport.Height, new( e.X, e.Y ), actions.Length );
            if ( row >= 0 ) {
                _flow.FocusRow( row );
                if ( e.Button == MouseButtons.Left ) _menu.Activate( _window, actions[row],
                    FleetHud.MenuVolumeStep( _view.Viewport.Width, _view.Viewport.Height, e.X ) );
            }
            return;
        }
        if ( _player.CurrentBriefing( ) is { } open ) {
            var briefingHit = FleetHud.HitBriefing( new( e.X, e.Y ), _view.Viewport.Width, _view.Viewport.Height, open.Later );
            if ( e.Button == MouseButtons.Left && briefingHit.Action == HudAction.Briefing ) {
                if ( briefingHit.Index == 2 ) _player.DeferBriefing( );
                else _player.ResolveBriefing( briefingHit.Index == 1 );
            }
            return;
        }
        if ( _player.Panels.CommandTab == CommandTab.Research && !_player.Galaxy ) {
            if ( e.Button == MouseButtons.Left && _hud.ResearchStation( _player.ResearchDesk, _player.Fleet, _view.Viewport.Width, _view.Viewport.Height, click: new( e.X, e.Y ) ) )
                _player.Panels.CommandTab = CommandTab.Hidden;
            return;
        }
        if ( _player.Galaxy ) {
            if ( e.Button == MouseButtons.Middle ) {
                _panStart = e.Location;
                _window.Capture = true;
            }
            if ( e.Button is MouseButtons.Left or MouseButtons.Right )
                _player.GalaxyCommand( new( e.X, e.Y ), _view.Viewport.Width, _view.Viewport.Height, e.Button == MouseButtons.Right, e.Clicks, ModifierSelection( ) );
            return;
        }
        var pointer = new Vector2( e.X, e.Y );
        if ( _player.Panels.CommandTab == CommandTab.Fleet ) {
            if ( e.Button != MouseButtons.Left ) return;
            var control = FleetHud.HitDesigner( pointer, _view.Viewport.Width, _view.Viewport.Height, _player.Designer );
            if ( control.Control == DesignerControl.Close ) _player.Panels.CommandTab = CommandTab.Hidden;
            else {
                _player.Designer.Click( _player.Fleet, control );
                if ( _player.Designer.Dragging ) _window.Capture = true;
            }
            return;
        }
        if ( _player.Briefings.Count == 0 && _player.Panels.Menu is { } popup ) {
            var popupHit = FleetHud.Hit( pointer, _view.Viewport.Width, _view.Viewport.Height, _player.Fleet, _player.Planet, _player.Panels );
            _player.Panels.Menu = null;
            if ( e.Button == MouseButtons.Left ) {
                if ( popupHit.Action == HudAction.Context ) _player.PlanetOrder( (PlanetAction)popupHit.Index, popup.Body );
                return;
            }
        }
        var hit = FleetHud.Hit( pointer, _view.Viewport.Width, _view.Viewport.Height, _player.Fleet, _player.Planet, _player.Panels, _player.Selection.Count != 0, _player.CurrentBriefing( ), navigator: _view.Navigator is not null );
        if ( hit.Action != HudAction.None ) {
            if ( e.Button == MouseButtons.Right && _player.Fleet.TrueScale && _player.Selection.Count > 0 &&
                 (Control.ModifierKeys & Keys.Shift) != 0 && hit.Action is HudAction.Squad or HudAction.SelectShip ) {
                int recipient = hit.Action == HudAction.SelectShip ? hit.Index : RescueTargetInSquad( hit.Index );
                if ( recipient >= 0 ) DispatchFuel( recipient );
                else _player.Notify( "EXPAND THE FLEET AND SHIFT-RIGHT-CLICK A SHIP" );
                return;
            }
            if ( e.Button == MouseButtons.Right && hit.Action == HudAction.Squad && _player.Fleet.Frontier ) {
                _names.Rename( _window, true, hit.Index );
                return;
            }
            if ( e.Button == MouseButtons.Right && hit.Action == HudAction.SelectShip && _player.Fleet.Frontier ) {
                _names.Rename( _window, false, outlinerShip: hit.Index );
                return;
            }
            if ( e.Button == MouseButtons.Left ) {
                switch ( hit.Action ) {
                    case HudAction.Pause: _player.Paused = !_player.Paused; break;
                    case HudAction.ToggleLayer:
                        _player.Panels.Layers ^= (HudLayers)hit.Index;
                        if ( (HudLayers)hit.Index == HudLayers.Traffic ) _player.Panels.InspectedTraffic = null;
                        if ( (HudLayers)hit.Index == HudLayers.Contacts ) _player.Panels.InspectedForeign = null;
                        break;
                    case HudAction.Navigate when _view.Navigator is { } view:
                        int destination = hit.Index switch {
                            -2 => view.MinorPrevious, -1 => view.Previous, 1 => view.Next, 2 => view.MinorNext, _ => view.Current
                        };
                        if ( destination >= 0 ) {
                            _camera.FocusBody( _player.Fleet, destination, _view.Interpolation );
                            _player.PlanetOrder( PlanetAction.Inspect, destination );
                        }
                        break;
                    case HudAction.Speed: _player.ChangeSpeed( increase: true ); break;
                    case HudAction.Slower: _player.ChangeSpeed( increase: false ); break;
                    case HudAction.ExpeditionRoute:
                        _player.ToggleGalaxy( );
                        _player.RouteTarget = FleetSimulation.Proxima;
                        break;
                    case HudAction.ResearchDetails:
                        var topic = (ResearchTopic)hit.Index;
                        var tech = FleetSimulation.Tech( topic );
                        var successors = Enumerable.Range( 0, ResearchCatalog.Current.Count ).Select( i => (ResearchTopic)i )
                            .Where( id => FleetSimulation.Tech( id ).Requires.Contains( topic ) );
                        string leads = string.Join( ", ", successors.Select( id => FleetSimulation.Tech( id ).Name ) );
                        string dependencies = string.Join( ", ", tech.Requires.Select( id => FleetSimulation.Tech( id ).Name ) );
                        string dossier = tech.Description + (dependencies.Length == 0 ? "" : $"\nREQUIRES {dependencies}") +
                            (leads.Length == 0 ? "" : $"\nOPENS {leads}");
                        _player.Briefings.Enqueue( (new( tech.Name, "RESEARCH DOSSIER", dossier, tech.Artwork,
                            "BACK TO RESEARCH", "CLOSE", tech.Benefit ), null, null) );
                        break;
                    case HudAction.Galaxy: _player.ToggleGalaxy( ); break;
                    case HudAction.Wing: _player.QueueWing( ); break;
                    case HudAction.Command: _player.Command( (CommandAction)hit.Index ); break;
                    case HudAction.Planet: _player.PlanetOrder( (PlanetAction)hit.Index, _player.Planet ); break;
                    case HudAction.OpenYard: _player.OpenYard( hit.Index ); break;
                    case HudAction.CloseYard: _player.Panels.YardInspector = -1; break;
                    case HudAction.BuildShip:
                        var hull = (HullBlueprint)hit.Index;
                        if ( _player.Fleet.QueueShip( _player.Panels.YardInspector, hull ) ) {
                            _player.Notify( $"{_player.Fleet.Hull( hull ).Name} QUEUED / {_player.Fleet.BodyName( _player.Panels.YardInspector )}" );
                            _audio.Cue( SoundCue.Order );
                        }
                        break;
                    case HudAction.CancelShip: _player.CancelOrder( _player.Fleet.CancelShip( _player.Panels.YardInspector, hit.Index ) ); break;
                    case HudAction.ToggleBuildCatalog:
                        _player.Panels.BuildCatalog = !_player.Panels.BuildCatalog;
                        _player.Panels.CatalogLayer = SiteLayer.Orbit;
                        _player.Panels.ColonyView = false;
                        break;
                    case HudAction.ToggleColonyView:
                        _player.Panels.ColonyView = !_player.Panels.ColonyView;
                        _player.Panels.BuildCatalog = false;
                        break;
                    case HudAction.Rations: _player.ToggleRations( hit.Index ); break;
                    case HudAction.FoodRoute: _player.StartFoodRoute( hit.Index ); break;
                    case HudAction.EndFoodRoute: _player.EndFoodRoute( hit.Index ); break;
                    case HudAction.Exchange: _player.Exchange( hit.Index / 4, hit.Index % 4 ); break;
                    case HudAction.DeskTrade:
                        _player.DeskTrade( (Stockpile)(hit.Index / (int)Stockpile.Count), (Stockpile)(hit.Index % (int)Stockpile.Count) );
                        break;
                    case HudAction.SitePower: _player.ToggleSitePower( _player.Planet, (PlanetFacility)hit.Index ); break;
                    case HudAction.TradePact: _player.SignPact( hit.Index ); break;
                    case HudAction.Mediate: _player.Mediate( ); break;
                    case HudAction.BackClaim: _player.BackClaim( hit.Index ); break;
                    case HudAction.BuildLayer:
                        _player.Panels.CatalogLayer = hit.Index > 0 ? (SiteLayer)(hit.Index - 1)
                            : _player.Panels.CatalogLayer == SiteLayer.Orbit ? SiteLayer.Surface : SiteLayer.Orbit;
                        break;
                    case HudAction.Colonize: _player.Settle( hit.Index ); break;
                    case HudAction.Climate:
                        if ( _player.Fleet.ClimateBlock( hit.Index ) is { } climateBlock ) _player.Notify( climateBlock );
                        else if ( _player.Fleet.BeginClimateProject( hit.Index ) ) _player.Notify( "CLIMATE PROJECT STARTED" );
                        break;
                    case HudAction.CancelColony:
                        if ( _player.Fleet.CancelColony( hit.Index ) ) _player.Notify( "SETTLEMENT ORDER CANCELED" );
                        break;
                    case HudAction.TransitObjective: _player.Fleet.CycleNavigationObjective( ); _player.Notify( $"NEW TRANSFERS / {_player.Fleet.NavigationObjective.ToString().ToUpperInvariant()}" ); break;
                    case HudAction.Stance: _player.CycleStance( ); break;
                    case HudAction.ShipService: _player.Service( (ServiceOrder)hit.Index ); break;
                    case HudAction.YardPage: _player.Panels.YardPage = hit.Index; break;
                    case HudAction.CloseIntel:
                        _player.Panels.InspectedForeign = null;
                        _player.Panels.InspectedTraffic = null;
                        break;
                    case HudAction.Rescue: _player.Rescue( ); break;
                    case HudAction.Automate: _player.ToggleAutomation( ); break;
                    case HudAction.YardTab:
                        _player.Panels.YardMilitary = hit.Index == 1;
                        _player.Panels.YardPage = 0;
                        break;
                    case HudAction.ShipDetails:
                        if ( _player.Selection.Count > 0 ) _player.Panels.ShipDetails = !_player.Panels.ShipDetails;
                        break;
                    case HudAction.ScrollFleet: _player.Panels.FleetScroll = hit.Index; break;
                    case HudAction.ToggleOutliner: _player.Panels.OutlinerCollapsed = !_player.Panels.OutlinerCollapsed; break;
                    case HudAction.ToggleFeed:
                        if ( hit.Index == 0 ) _player.Panels.CameraCollapsed = !_player.Panels.CameraCollapsed;
                        else _player.Panels.ScopeCollapsed = !_player.Panels.ScopeCollapsed;
                        break;
                    case HudAction.FilterOutliner:
                        _player.Panels.OutlinerFilter = _player.Panels.OutlinerFilter switch {
                            FleetFilter.All => FleetFilter.Civilian, FleetFilter.Civilian => FleetFilter.Naval, _ => FleetFilter.All
                        };
                        _player.Panels.FleetScroll = 0;
                        break;
                    case HudAction.ResearchPage: _player.Panels.ResearchBranch = (ResearchBranch)hit.Index; break;
                    case HudAction.LedgerView: _player.Panels.LedgerView = Math.Clamp( hit.Index, 0, FleetHud.WorldsView ); break;
                    case HudAction.ResearchStart:
                        _player.StartResearch( (ResearchTopic)hit.Index );
                        break;
                    case HudAction.Decision: _player.OpenDecision( hit.Index ); break;
                    case HudAction.UpgradeSite:
                        var upgrade = (PlanetFacility)hit.Index;
                        if ( _player.Fleet.UpgradeBlock( _player.Planet, upgrade ) is { } block ) _player.Notify( block );
                        else if ( _player.Fleet.UpgradeSite( _player.Planet, upgrade ) )
                            _player.Notify( FleetSimulation.Facility( upgrade ).UpgradeLevels > 1
                                ? $"{FleetHud.SiteName( upgrade )} REFIT QUEUED: {_player.Fleet.NextUpgradeName( _player.Planet, upgrade )}"
                                : $"{FleetHud.SiteName( upgrade )} UPGRADE QUEUED" );
                        break;
                    case HudAction.BuildSite: _player.BuildProject( _player.Planet, (PlanetFacility)hit.Index ); break;
                    case HudAction.CancelSite: _player.CancelOrder( _player.Fleet.CancelSite( _player.Planet, (PlanetFacility)hit.Index ) ); break;
                    case HudAction.MergeFleets: _player.OrganizeFleets( false ); break;
                    case HudAction.SplitFleets: _player.OrganizeFleets( true ); break;
                    case HudAction.ExpandFleet:
                        int fleetId = _player.Fleet.FleetId( hit.Index );
                        if ( !_player.Panels.ExpandedFleets.Add( fleetId ) ) _player.Panels.ExpandedFleets.Remove( fleetId );
                        break;
                    case HudAction.SelectShip when _player.Fleet.Alive( hit.Index ):
                        _player.Selection.Click( _player.Fleet, hit.Index, false, ModifierSelection() );
                        _player.Planet = _player.Panels.YardInspector = -1;
                        if ( e.Clicks >= 2 ) _camera.TrackUnit( _player.Fleet, new( _player.Fleet.SquadronOf( hit.Index ), hit.Index ), _view.Interpolation );
                        break;
                    case HudAction.QuickOrder:
                        _player.IssueQuickOrder( hit.Index / (int)QuickOrder.Count, (QuickOrder)(hit.Index % (int)QuickOrder.Count) );
                        break;
                    case HudAction.Squad when _player.Fleet.ShipCount( hit.Index ) > 0:
                        _player.Selection.Squadron( _player.Fleet, hit.Index, ModifierSelection( ) );
                        if ( _player.Fleet.Frontier ) _player.Panels.OrderFleet = _player.Fleet.FleetId( hit.Index );
                        _player.Planet = _player.Panels.YardInspector = -1;
                        if ( e.Clicks >= 2 ) _camera.TrackUnit( _player.Fleet, new( hit.Index ), _view.Interpolation );
                        break;
                }
            }
            return;
        }
        if ( e.Button == MouseButtons.Middle ) {
            _panStart = e.Location;
            _tilting = (Control.ModifierKeys & Keys.Shift) != 0;
            _window.Capture = true;
            return;
        }
        if ( e.Button == MouseButtons.Left ) {
            _dragStart = _dragEnd = e.Location;
            _dragMode = ModifierSelection( );
            _window.Capture = true;
            return;
        }
        if ( e.Button != MouseButtons.Right ) return;
        var dimensions = new Vector2( _view.Viewport.Width, _view.Viewport.Height );
        if ( _player.Fleet.TrueScale && (Control.ModifierKeys & Keys.Shift) != 0 && _player.Selection.Count > 0 ) {
            int recipient = CommandSelection.Hit( _player.Fleet, pointer, _view.ViewProjection, _view.Origin, dimensions, 0, _view.Interpolation );
            if ( recipient >= 0 ) {
                DispatchFuel( recipient );
                return;
            }
        }
        int enemy = _player.Selection.Count == 0 ? -1 : CommandSelection.Hit( _player.Fleet, pointer, _view.ViewProjection, _view.Origin, dimensions, -2, _view.Interpolation );
        if ( enemy >= 0 ) {
            if ( _player.Fleet.Frontier && !_player.HasArmedSelection( ) ) { _player.Notify( "SELECT A WARSHIP TO ATTACK" ); return; }
            _player.Selection.Issue( _player.Fleet, default, hostile: enemy );
            _player.Notify( $"{_player.SelectionName( )} ATTACKING SHIP {enemy + 1:D2}" );
        } else if ( _view.PickBody( _player.Fleet, e.Location ) is >= 0 and var body ) {
            if ( _player.Fleet.ChartOnly ) { _player.Planet = body; return; }
            _player.Panels.Menu = new( pointer, body );
            return;
        } else {
            if ( _player.Selection.Count == 0 || !_view.TryPick( e.Location, out var target ) ) return;
            if ( !_player.Selection.Issue( _player.Fleet, target ) ) { _player.Notify( "OUTSIDE ROUND TRIP RANGE / RESEARCH DRIVE" ); return; }
            _player.Notify( $"{_player.SelectionName( )} TRANSFER PLOTTED" );
        }
        _audio.Cue( SoundCue.Order );
    }

    private int RescueTargetInSquad( int squad ) {
        if ( _player.Fleet.FleetStrength( squad ) != 1 ) return -1;
        for ( int ship = _player.Fleet.FirstShip( squad ); ship >= 0 && ship < _player.Fleet.Count &&
              _player.Fleet.SquadronOf( ship ) == squad; ++ship )
            if ( _player.Fleet.Alive( ship ) ) return ship;
        return -1;
    }

    private void DispatchFuel( int recipient ) {
        int sent = 0;
        for ( int ship = 0; ship < _player.Fleet.Count; ++ship )
            if ( _player.Selection.Ships[ship] && _player.Fleet.OrderFuelRendezvous( ship, recipient ) ) ++sent;
        _player.Notify( sent > 0 ? $"FUEL RENDEZVOUS / {sent} SHIP(S) DISPATCHED" : "NO ELIGIBLE FUEL DONORS OR TARGET FULL" );
        if ( sent > 0 ) _audio.Cue( SoundCue.Order );
    }

    private void OnMouseLeave( object? sender, EventArgs e ) => Mouse = null;

    private void OnMouseMove( object? sender, MouseEventArgs e ) {
        if ( _flow.Screen != GameScreen.Flight ) {
            _flow.FocusRow( FleetHud.MenuHit( _view.Viewport.Width, _view.Viewport.Height, new( e.X, e.Y ), _flow.Actions.Length ) );
            return;
        }
        Mouse = e.Location;
        if ( _player.Galaxy ) {
            if ( _panStart is { } last && e.Button == MouseButtons.Middle ) {
                var drag = new Vector2( (e.X - last.X) / (float)_view.Viewport.Width, (e.Y - last.Y) / (float)_view.Viewport.Height );
                // Shift turns and tilts the 3D chart; a plain drag pans it.
                _player.GalaxyView = (Control.ModifierKeys & Keys.Shift) != 0 ? _player.GalaxyView.Turn( drag ) : _player.GalaxyView.Pan( drag );
                _panStart = e.Location;
            }
            return;
        }
        if ( _dragStart is not null ) { _dragEnd = e.Location; return; }
        if ( _panStart is not { } previous ) return;
        if ( e.Button != MouseButtons.Middle ) { _panStart = null; return; }
        if ( _tilting ) {
            _camera.Orbit( e.X - previous.X, e.Y - previous.Y );
        } else if ( _player.Fleet.TrueScale ) {
            if ( _view.TryViewPoint( previous, out var fromView ) && _view.TryViewPoint( e.Location, out var toView ) )
                _camera.LookAt( _player.Fleet, _camera.Focus + WorldPoint.Delta( fromView, toView ) );
        } else if ( _view.TryPick( previous, out var from ) &&
             _view.TryPick( e.Location, out var to ) )
            _camera.LookAt( _player.Fleet, _camera.Focus + (from - to) );
        _panStart = e.Location;
    }

    private void OnMouseCaptureChanged( object? sender, EventArgs e ) {
        // WinForms releases capture before raising MouseUp. Let that handler finish the gesture.
        if ( _window.Capture || _window.IsDisposed ) return;
        _window.BeginInvoke( () => {
            if ( _window.Capture ) return;
            _panStart = _dragStart = null;
            _player.Designer.Release( default );
        } );
    }

    private void OnMouseUp( object? sender, MouseEventArgs e ) {
        if ( _flow.Screen != GameScreen.Flight ) return;
        if ( _player.Panels.CommandTab == CommandTab.Fleet && _player.Designer.Dragging && e.Button == MouseButtons.Left ) {
            _player.Designer.Release( _player.CurrentBriefing( ) is null
                ? FleetHud.HitDesigner( new( e.X, e.Y ), _view.Viewport.Width, _view.Viewport.Height, _player.Designer ) : default );
            _window.Capture = false;
            return;
        }
        if ( e.Button == MouseButtons.Middle ) { _panStart = null; _window.Capture = false; return; }
        if ( e.Button != MouseButtons.Left || _dragStart is not { } start ) return;
        _dragStart = null;
        _window.Capture = false;
        var dimensions = new Vector2( _view.Viewport.Width, _view.Viewport.Height );
        if ( IsDrag( start, e.Location ) ) {
            _player.Panels.InspectedTraffic = null;
            _player.Panels.InspectedForeign = null;
            _player.Selection.Box( _player.Fleet, DragRect( start, e.Location ), _view.ViewProjection, _view.Origin, dimensions, _dragMode, _view.Interpolation );
            _player.Planet = -1;
            _lastClickShip = -1;
        } else {
            int ship = CommandSelection.Hit( _player.Fleet, new( e.X, e.Y ), _view.ViewProjection, _view.Origin, dimensions, 0, _view.Interpolation );
            var pixel = new Vector2( e.X, e.Y );
            int bodyAt = _view.PickBody( _player.Fleet, e.Location );
            var traffic = (_player.Panels.Layers & HudLayers.Traffic) != 0 ? _view.PickTraffic( _player.Fleet, pixel ) : null;
            int hitSite = _player.Fleet.Frontier ? _view.PickSite( pixel ) : -1;
            bool contactsShown = _player.Fleet.Frontier && (_player.Panels.Layers & HudLayers.Contacts) != 0;
            var foreign = contactsShown ? _view.PickContact( _player.Fleet, pixel ) : null;
            if ( contactsShown && ship < 0 && bodyAt < 0 && hitSite < 0 &&
                 CommandSelection.Hit( _player.Fleet, pixel, _view.ViewProjection, _view.Origin, dimensions, -1, _view.Interpolation ) is >= 0 and var observed &&
                 _player.Fleet.SideOf( observed ) != (int)FactionId.Sol )
                foreign = new( observed, _player.Fleet.ShipGeneration( observed ) );
            if ( ship < 0 && bodyAt < 0 && hitSite < 0 && _dragMode == SelectionMode.Replace && (traffic is not null || foreign is not null) ) {
                _player.Selection.Clear( );
                _player.Panels.InspectedTraffic = foreign is null ? traffic : null;
                _player.Panels.InspectedForeign = foreign;
                _player.Planet = _player.Panels.YardInspector = -1;
                _player.Panels.BuildCatalog = false;
                _lastClickShip = _lastClickBody = -1;
                return;
            }
            _player.Panels.InspectedTraffic = null;
            _player.Panels.InspectedForeign = null;

            if ( hitSite >= 0 && _view.ScreenSites[hitSite] is { Facility: PlanetFacility.Yard } yard && _player.Fleet.CanOpenYard( yard.Body ) ) {
                _player.OpenYard( yard.Body );
                _lastClickShip = -1;
                return;
            }
            int hitBody = ship < 0 ? hitSite >= 0 ? _view.ScreenSites[hitSite].Body : bodyAt : -1;
            if ( hitBody >= 0 ) {
                long now = Environment.TickCount64;
                var tolerance = SystemInformation.DoubleClickSize;
                bool doubleClick = e.Clicks >= 2 || _lastClickBody == hitBody && now - _lastClickTime <= SystemInformation.DoubleClickTime &&
                    Math.Abs( _lastClickPoint.X - e.X ) <= tolerance.Width && Math.Abs( _lastClickPoint.Y - e.Y ) <= tolerance.Height;
                if ( doubleClick ) _camera.TrackBody( _player.Fleet, hitBody, _view.Interpolation );
                _lastClickBody = doubleClick ? -1 : hitBody;
                _lastClickTime = now;
                _lastClickPoint = e.Location;
                _player.Planet = hitBody;
                _player.Panels.YardInspector = -1;
                _player.Panels.BuildCatalog = false;
            }
            else {
                _lastClickBody = -1;
                long now = Environment.TickCount64;
                var tolerance = SystemInformation.DoubleClickSize;
                bool squad = ship >= 0 && _dragMode == SelectionMode.Replace && (e.Clicks >= 2 ||
                    _lastClickShip == ship && now - _lastClickTime <= SystemInformation.DoubleClickTime &&
                    Math.Abs( _lastClickPoint.X - e.X ) <= tolerance.Width / 2 &&
                    Math.Abs( _lastClickPoint.Y - e.Y ) <= tolerance.Height / 2);
                _player.Selection.Click( _player.Fleet, ship, squad, _dragMode );
                _lastClickShip = squad || _dragMode != SelectionMode.Replace ? -1 : ship;
                _lastClickPoint = e.Location;
                _lastClickTime = now;
                _player.Planet = -1;
                return;
            }
            _lastClickShip = -1;
        }
    }

    private void OnMouseWheel( object? sender, MouseEventArgs e ) {
        float hudScale = HudCanvas.ScaleFor( _view.Viewport.Width, _view.Viewport.Height );
        if ( _flow.Screen == GameScreen.ResearchArchive ) {
            FleetHud.ScrollTree( _archive, _view.Viewport.Width / hudScale, _view.Viewport.Height / hudScale, -Math.Sign( e.Delta ) );
            return;
        }
        if ( _flow.Screen != GameScreen.Flight ) return;
        if ( _player.Galaxy ) {
            if ( _player.CurrentBriefing() is null ) _player.GalaxyView = _player.GalaxyView.ZoomAt(
                new( e.X / (float)_view.Viewport.Width, e.Y / (float)_view.Viewport.Height ), MathF.Pow( 1.24f, e.Delta / 120f ) );
            return;
        }
        if ( _player.Panels.CommandTab == CommandTab.Research ) {
            FleetHud.ScrollTree( _player.ResearchDesk, _view.Viewport.Width / hudScale, _view.Viewport.Height / hudScale, -Math.Sign( e.Delta ) );
            return;
        }
        if ( !_player.Galaxy && _player.Briefings.Count == 0 && _player.Panels.Menu is null && FleetHud.ScrollOutliner( new( e.X, e.Y ), _view.Viewport.Width,
            _view.Viewport.Height, _player.Fleet, Math.Sign( e.Delta ), ref _player.Panels.FleetScroll, _player.Panels ) ) return;
        if ( _player.Galaxy || _player.Panels.Menu is not null || FleetHud.Hit( new( e.X, e.Y ), _view.Viewport.Width, _view.Viewport.Height, _player.Fleet, _player.Planet, _player.Panels, _player.Selection.Count != 0, _player.CurrentBriefing( ) ).Action != HudAction.None ) return;
        WorldPoint? anchor = null;
        if ( !_camera.Tracking && (_player.Fleet.TrueScale ? _view.TryViewPoint( e.Location, out var point ) : _view.TryPick( e.Location, out point )) )
            anchor = point;
        _camera.ZoomBy( _player.Fleet, e.Delta / 120f, anchor );
    }

    private static bool IsDrag( Point from, Point to ) => Math.Abs( from.X - to.X ) > 5 || Math.Abs( from.Y - to.Y ) > 5;

    private static Vector4 DragRect( Point a, Point b ) =>
        new( Math.Min( a.X, b.X ), Math.Min( a.Y, b.Y ), Math.Max( a.X, b.X ), Math.Max( a.Y, b.Y ) );
}
