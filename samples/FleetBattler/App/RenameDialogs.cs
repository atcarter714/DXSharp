namespace FleetBattler;

// The modeless rename editors for the faction, a body, a fleet or a ship. One editor is open at a time and the
// simulation keeps running behind it. A save renames whatever was chosen when the editor opened, if it still exists.
internal sealed class RenameDialogs {
    private readonly PlayerState _player;
    private readonly GameFlow _flow;

    internal RenameDialogs( PlayerState player, GameFlow flow ) {
        _player = player;
        _flow = flow;
        // Switching systems drops whatever an open editor was renaming.
        player.SystemEntered += Close;
    }

    internal Form? Editor { get; private set; }

    internal void Close( ) => Editor?.Close( );

    internal void RenameFaction( Form window ) {
        if ( Editor is { } existing ) { existing.Activate(); return; }
        var editor = CreateNameEditor( "faction", _player.FactionName, name => {
            if ( string.IsNullOrWhiteSpace( name ) ) return;
            _player.FactionName = name.Trim();
            _player.Campaign.PlayerFaction.Name = _player.FactionName;
            if ( !_flow.IsTitle ) _player.Notify( $"FACTION / {_player.FactionName}" );
        } );
        Editor = editor;
        editor.FormClosed += ( _, _ ) => Editor = null;
        editor.Show( window );
    }

    internal void Rename( Form window, bool forceFleet, int outlinerSquad = -1, int outlinerShip = -1 ) {
        if ( Editor is { } existing ) {
            existing.Activate( );
            return;
        }
        int ship = outlinerShip >= 0 ? outlinerShip : _player.Selection.Primary;
        int squad = outlinerSquad >= 0 ? outlinerSquad : ship >= 0 ? _player.Fleet.SquadronOf( ship ) : -1;
        int body = !forceFleet && outlinerShip < 0 ? _player.Planet : -1;
        bool fleetLabel = body < 0 && outlinerShip < 0 && (forceFleet || _player.Selection.Count > 1);
        if ( body < 0 && (fleetLabel ? squad < 0 || !_player.Fleet.IsPlayerSquad( squad ) || _player.Fleet.ShipCount( squad ) == 0
            : ship < 0 || !_player.Fleet.Alive( ship ) || _player.Fleet.FactionOf( ship ) != FactionId.Sol) ) return;

        var target = _player.Fleet;
        int fleetId = fleetLabel ? target.FleetId( squad ) : -1;
        int generation = body < 0 && !fleetLabel ? target.ShipGeneration( ship ) : -1;
        string kind = body >= 0 ? "body" : fleetLabel ? "fleet" : "ship";
        string current = body >= 0 ? target.BodyName( body )
            : fleetLabel ? target.FleetName( squad ) ?? target.DefaultFleetName( squad ) : target.ShipName( ship ) ?? "";

        var editor = CreateNameEditor( kind, current, name => {
            bool renamed = target == _player.Fleet && (body >= 0 ? target.RenameBody( body, name )
                : fleetLabel ? target.RenameFleetById( fleetId, name )
                : target.ShipGeneration( ship ) == generation && target.RenameShip( ship, name ));
            _player.Notify( renamed ? "NAME UPDATED" : "RENAME TARGET NO LONGER AVAILABLE" );
        } );
        Editor = editor;
        editor.FormClosed += ( _, _ ) => Editor = null;
        editor.Show( window );
    }

    private static Form CreateNameEditor( string kind, string current, Action<string> saveName ) {
        var editor = new Form {
            Text = $"Rename {kind}", StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, AutoScaleMode = AutoScaleMode.Font,
            MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false
        };
        var layout = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding( 12 ) };
        var prompt = new Label { AutoSize = true, Text = "Use 1–18 letters, numbers, spaces or dashes." };
        var input = new TextBox { Text = current, MaxLength = 18, Anchor = AnchorStyles.Left | AnchorStyles.Right };
        var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right, WrapContents = false };
        var save = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", AutoSize = true };
        save.Enabled = FleetSimulation.NormalizeName( input.Text ) is not null;
        input.TextChanged += ( _, _ ) => save.Enabled = FleetSimulation.NormalizeName( input.Text ) is not null;
        save.Click += ( _, _ ) => {
            if ( FleetSimulation.NormalizeName( input.Text ) is not { } name ) return;
            saveName( name );
            editor.Close( );
        };
        cancel.Click += ( _, _ ) => editor.Close( );
        buttons.Controls.AddRange( [save, cancel] );
        layout.Controls.Add( prompt, 0, 0 );
        layout.Controls.Add( input, 0, 1 );
        layout.Controls.Add( buttons, 0, 2 );
        editor.Controls.Add( layout );
        editor.AcceptButton = save;
        editor.CancelButton = cancel;
        editor.Shown += ( _, _ ) => {
            input.Focus( );
            input.SelectAll( );
        };
        return editor;
    }
}
