using DXSharp.Framework.Desktop;
using DXSharp.Graphics;

namespace FleetBattler;

static class FleetWindow {
    // Wires the app together and runs the window. PlayerState holds what the player is doing; the screens draw it; InputRouter
    // turns window input into PlayerState changes; WindowQualification scripts the test runs. Each frame AppHost picks the
    // screen for the current GameFlow state, and FrameView carries what was drawn back to input for picking.
    internal static DesktopRunResult Run( GraphicsDevice device, SceneAssets assets, FleetAudio audio, FleetSimulation initial, uint seed,
        int frameLimit, bool resizeTest, bool viewTest, GameSettings settings, bool startGalaxy, FleetScenario? scenario ) {
        var player = new PlayerState( initial, new FleetCampaign( initial, seed ), scenario, audio, startGalaxy || viewTest );
        var view = new FrameView( SystemView.StationSlots );
        var hud = new FleetHud( assets.Atlas, assets.Icons );
        var display = new FullscreenToggle( );
        var camera = new SystemCamera( initial );
        var work = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size( 1600, 900 );
        var windowSize = new Size( Math.Max( 320, work.Width - 20 ), Math.Max( 240, work.Height - 52 ) );
        using var catalogs = FleetContent.Read( "scenarios", "scenarios" );
        var choices = catalogs.RootElement.GetProperty( "scenarios" ).EnumerateArray( ).Select( row => new ScenarioChoice(
            Id: row.GetProperty( "id" ).GetString( )!, Name: row.GetProperty( "name" ).GetString( )!.ToUpperInvariant( ),
            Description: row.TryGetProperty( "description", out var text ) ? text.GetString( )!.ToUpperInvariant( ) : "EXPLORE SOL AND ESTABLISH AN INTERSTELLAR COLONY." ) )
            .Append( new( "", "FLEET SKIRMISH", "COMMAND A FLEET IN A CONTESTED SYSTEM." ) ).ToArray();
        int firstScenario = Math.Max( 0, Array.FindIndex( choices, entry => entry.Id == (settings.MenuTest ? "assembly" : "frontier") ) );
        var flow = new GameFlow( choices, firstScenario, settings.ShowMenu );
        var archive = new ResearchDesk();
        var names = new RenameDialogs( player, flow );
        var menus = new MenuScreen( flow, audio, display, player, names, hud, assets, view );
        var input = new InputRouter( flow, audio, display, hud, archive, camera, player, view, menus, names );
        var system = new SystemView( assets, hud, player, view, camera, input, initial.Capacity );
        var flight = new FlightScreen( player, view, hud, assets, input, system );
        var host = new AppHost( flow, audio, player, view, assets.Traffic, assets.Tactics, seed, menus, new ArchiveScreen( archive, hud, assets, view ), flight );
        var qualification = new WindowQualification( settings, resizeTest, viewTest, flow, audio, display, hud, archive, camera, player, view, menus, names );

        var run = DesktopGame.Run( device, new( ) {
            Title = "DXSharp · Fleet Battler", EnableDepth = true, FramesInFlight = assets.Uploads.Count, FrameLimit = frameLimit,
            ClientSize = viewTest ? new Size( 780, 490 ) : windowSize, ClearColor = new( 0.017f, 0.025f, 0.048f, 1 )
        }, host.Draw, ( window, result ) => {
            if ( result.Frames == 1 ) {
                if ( settings.Fullscreen ) display.Toggle( window );
                window.KeyPreview = true;
                input.Attach( window );
            }
            qualification.AfterFrame( window, result );
        } );
        qualification.Finish( host.FrameSlotsUsed, assets.Uploads.Count, flight );
        return run;
    }

}
