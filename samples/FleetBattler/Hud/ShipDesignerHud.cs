using System.Numerics;
using FleetBattler.Orbits;

namespace FleetBattler;

internal enum DesignerControl { None, Close, Hull, Slot, Module, Save, Reset, NextPage, Tab }
internal readonly record struct DesignerHit( DesignerControl Control, int Index = 0 );

// The ship designer's state: which hull is open, the draft fit, and the slot row being filled. A row id below
// ModuleSlot.Count is a combat module slot; ModuleSlot.Count plus a FitSlot is a hull fitting row.
internal sealed class ShipDesigner {
    internal const int MaxRows = (int)ModuleSlot.Count + 2;
    internal const int FitRow = (int)ModuleSlot.Count;
    internal HullBlueprint Hull { get; private set; } = HullBlueprint.Corvette;
    internal ShipDesign Draft { get; private set; }
    internal bool Military { get; private set; } = true;
    // Whether the open campaign flies true-scale orbits, which decides whether tanks and engines are listed.
    internal bool TrueScale { get; private set; }
    internal int Slot { get; private set; }
    internal const int PageSize = 4;
    internal int Page { get; private set; }
    internal int Option { get; private set; } = -1;
    internal string Message { get; private set; } = "SELECT OR DRAG A MODULE";
    internal bool Dragging { get; private set; }

    internal HullRole Role => FleetSimulation.BlueprintRole( Hull );
    internal static bool IsFitRow( int row ) => row >= FitRow;
    internal static FitSlot FitOf( int row ) => (FitSlot)(row - FitRow);

    // The slot rows the open hull has, top to bottom: its fittings, then a warship's combat modules nearest the module
    // cards. Tanks and engines only matter where ships fly true-scale orbits, so other scenarios leave them out.
    internal static int Rows( HullBlueprint hull, bool trueScale, Span<int> rows ) {
        var role = FleetSimulation.BlueprintRole( hull );
        bool military = FleetSimulation.IsMilitary( hull );
        int count = 0;
        for ( var slot = (FitSlot)0; slot < FitSlot.Count && count < rows.Length; ++slot ) {
            if ( !trueScale && slot is FitSlot.Tanks or FitSlot.Engine ) continue;
            if ( military && slot is FitSlot.Hold or FitSlot.Gear ) continue;
            if ( Fittings.HasSlot( role, slot ) ) rows[count++] = FitRow + (int)slot;
        }
        if ( military )
            for ( int i = 0; i < (int)ModuleSlot.Count; ++i ) rows[count++] = i;
        return count;
    }

    // The options a row offers the open hull, as module or fitting ids.
    internal static int Choices( HullRole role, int row, Span<int> ids ) {
        if ( IsFitRow( row ) ) return Fittings.Choices( role, FitOf( row ), ids );
        int count = Math.Min( ids.Length, GameCatalog.Options( (ModuleSlot)row ).Length );
        for ( int i = 0; i < count; ++i ) ids[i] = i;
        return count;
    }

    internal static string OptionName( int row, int id ) =>
        IsFitRow( row ) ? Fittings.Option( FitOf( row ), id ).Name : GameCatalog.Module( (ModuleSlot)row, id ).Name;
    internal static ResearchTopic? OptionRequirement( int row, int id ) =>
        IsFitRow( row ) ? Fittings.Option( FitOf( row ), id ).Requirement : GameCatalog.Module( (ModuleSlot)row, id ).Requirement;
    internal int Installed( int row ) => IsFitRow( row ) ? Draft.Fit.Variant( FitOf( row ) ) : Draft.Variant( (ModuleSlot)row );

    internal void Open( FleetSimulation fleet, HullBlueprint hull ) {
        Hull = hull;
        Military = FleetSimulation.IsMilitary( hull );
        TrueScale = fleet.TrueScale;
        Draft = fleet.Blueprint( hull );
        Span<int> rows = stackalloc int[MaxRows];
        Slot = Military ? (int)ModuleSlot.Weapon : Rows( hull, fleet.TrueScale, rows ) > 0 ? rows[0] : FitRow;
        Page = 0;
        Option = -1;
        Dragging = false;
        Message = Military ? "SELECT OR DRAG A MODULE" : "SELECT OR DRAG A FITTING";
    }

    internal void Click( FleetSimulation fleet, DesignerHit hit ) {
        Span<int> ids = stackalloc int[64];
        switch ( hit.Control ) {
            case DesignerControl.NextPage:
                Page = (Page + 1) % Math.Max( 1, (Choices( Role, Slot, ids ) + PageSize - 1) / PageSize );
                Option = -1; Dragging = false; break;
            case DesignerControl.Tab:
                Span<HullBlueprint> hulls = stackalloc HullBlueprint[(int)HullBlueprint.Count];
                if ( FleetSimulation.YardHulls( hit.Index != 0, hulls ) > 0 && (hit.Index != 0) != Military ) Open( fleet, hulls[0] );
                break;
            case DesignerControl.Hull: Open( fleet, (HullBlueprint)hit.Index ); break;
            case DesignerControl.Slot:
                if ( Option >= 0 && Slot == hit.Index ) Drop( hit.Index );
                else { Slot = hit.Index; Page = 0; Option = -1; Message = IsFitRow( Slot ) ? "SELECT OR DRAG A FITTING" : "SELECT OR DRAG A MODULE"; }
                break;
            case DesignerControl.Module:
                if ( OptionRequirement( Slot, hit.Index ) is { } tech && !fleet.Researched( tech ) ) {
                    Message = $"REQUIRES {FleetSimulation.Tech( tech ).Name}";
                    Option = -1;
                    break;
                }
                Option = hit.Index;
                Dragging = true;
                Message = $"PLACE {OptionName( Slot, hit.Index )}";
                break;
            case DesignerControl.Save:
                Message = fleet.DesignBlock( Hull, Draft ) is { } block ? block
                    : fleet.SaveDesign( Hull, Draft ) ? "DESIGN SAVED / NEW BUILDS AND REFITS" : "DESIGN NOT SAVED";
                break;
            case DesignerControl.Reset: Open( fleet, Hull ); break;
        }
    }

    internal void Release( DesignerHit target ) {
        if ( !Dragging ) return;
        Dragging = false;
        if ( target.Control == DesignerControl.Module && target.Index == Option ) Drop( Slot );
        else if ( target.Control == DesignerControl.Slot ) Drop( target.Index );
    }

    private void Drop( int target ) {
        if ( target != Slot ) { Message = IsFitRow( Slot ) ? "FITTING DOES NOT FIT THIS SLOT" : "MODULE DOES NOT FIT THIS SLOT"; return; }
        Draft = IsFitRow( Slot ) ? Draft with { Fit = Draft.Fit.Install( FitOf( Slot ), Option ) } : Draft.Install( (ModuleSlot)Slot, Option );
        Option = -1;
        Message = Draft.Valid || !Military ? "FITTED / SAVE TO APPLY" : "FITTED / REACTOR OVERLOAD";
    }
}

internal sealed partial class FleetHud {
    private static readonly string[] FitLabels = ["TANKS", "ENGINE", "HOLD", "GEAR"];

    // The icon for a designer row and the option in it: a weapon shows its family, everything else its slot.
    private static HudSprite RowSprite( int row, int option ) => ShipDesigner.IsFitRow( row )
        ? HudSprites.For( ShipDesigner.FitOf( row ) )
        : HudSprites.For( (ModuleSlot)row, row == (int)ModuleSlot.Weapon ? GameCatalog.Module( ModuleSlot.Weapon, option ).Family : default );
    private const float DesignerMinHeight = 310;

    private readonly record struct DesignerLayout( float X, float Y, float Width, float Height ) {
        internal float HullWidth => Width >= 540 ? 118 : 82;
        internal float FitWidth => Width - HullWidth - StatsWidth - 40;
        internal float StatsWidth => Width >= 540 ? 146 : 106;
        internal float FitX => X + 18 + HullWidth;
        internal float StatsX => X + Width - StatsWidth - 12;
        internal float ModuleY => Y + Height - 89;
        // Slot rows stack up from the module cards; the preview keeps room for the most rows any hull has.
        internal float SlotY( int i, int rows ) => ModuleY - (rows - i) * 21 - 6;
        internal float PreviewHeight => SlotY( 0, ShipDesigner.MaxRows ) - Y - 61;
        internal float OptionWidth( int count ) => (Width - 24 - (count - 1) * 5) / count;
        internal float TabWidth => (HullWidth - 3) * 0.5f;
    }

    private static DesignerLayout DesignerArea( Layout layout ) {
        float width = Math.Min( 920, layout.Width - 28 );
        float height = Math.Min( 550, layout.Height - 75 );
        return new( (layout.Width - width) * 0.5f, 60, width, height );
    }

    internal static Vector4 DesignerPreview( int width, int height ) {
        float scale = HudCanvas.ScaleFor( width, height );
        var a = DesignerArea( new( width / scale, height / scale ) );
        float h = a.PreviewHeight;
        return h >= 26 && a.Height >= DesignerMinHeight ? new Vector4( a.FitX, a.Y + 34, a.FitWidth, h ) * scale : default;
    }

    private void DrawDesigner( Layout layout, FleetSimulation fleet, ShipDesigner designer, Vector2? pointer ) {
        var a = DesignerArea( layout );
        float x = a.X, y = a.Y;
        var draft = designer.Draft;
        var hull = fleet.Hull( designer.Hull, draft );
        bool military = designer.Military;
        _canvas.Overlay = 2;
        PanelAt( x, y, a.Width, a.Height, SpaceDraw.Cyan );
        Icon( HudIcon.Design, x + 12, y + 10, 16, SpaceDraw.Cyan );
        _canvas.Text( "SHIP DESIGNER", x + 36, y + 13, 1.45f, White );
        Button( x + a.Width - 35, y + 7, 24, "X", true );
        if ( a.Height < DesignerMinHeight ) {
            _canvas.FitText( "ENLARGE THE WINDOW TO FIT MODULES", x + 13, y + 49, a.Width - 27, 1, Label );
            _canvas.Overlay = 0;
            return;
        }
        float side = x + 10;
        Button( side, y + 37, a.TabWidth, "CIVIL", true, !military );
        Button( side + a.TabWidth + 3, y + 37, a.TabWidth, "MILITARY", true, military );
        Span<HullBlueprint> blueprints = stackalloc HullBlueprint[(int)HullBlueprint.Count];
        int hullCount = FleetSimulation.YardHulls( military, blueprints );
        for ( int i = 0; i < hullCount; ++i ) {
            var item = blueprints[i];
            var definition = GameCatalog.Hull( FleetSimulation.BlueprintRole( item ) );
            bool unlocked = definition.Requirement is not { } requirement || fleet.Researched( requirement );
            float row = y + 61 + i * 21;
            _canvas.Rect( side, row, a.HullWidth, 19, item == designer.Hull ? Active : Well );
            _canvas.FitText( definition.Name, side + 5, row + 6, a.HullWidth - 9, 1, unlocked ? White : Disabled );
        }

        float previewHeight = a.PreviewHeight;
        if ( previewHeight >= 26 ) {
            _canvas.Rect( a.FitX, y + 34, a.FitWidth, previewHeight, Well );
            _canvas.Rect( a.FitX, y + 34 + previewHeight, a.FitWidth, 17, Well );
            _canvas.FitText( hull.Name, a.FitX + 5, y + 38 + previewHeight, a.FitWidth - 10, 1, SpaceDraw.Cyan );
        }

        Span<int> rows = stackalloc int[ShipDesigner.MaxRows];
        int rowCount = ShipDesigner.Rows( designer.Hull, designer.TrueScale, rows );
        for ( int i = 0; i < rowCount; ++i ) {
            int id = rows[i];
            float row = a.SlotY( i, rowCount );
            _canvas.Rect( a.FitX, row, a.FitWidth, 18, designer.Slot == id ? Active : Well );
            float label = a.FitWidth >= 215 ? 78 : 58;
            string name = ShipDesigner.IsFitRow( id ) ? FitLabels[(int)ShipDesigner.FitOf( id )] : ModuleLabels[id];
            _canvas.FitText( name, a.FitX + 5, row + 6, label - 6, 1, ShipDesigner.IsFitRow( id ) ? EnergyTint : Label );
            _canvas.FitText( ShipDesigner.OptionName( id, designer.Installed( id ) ), a.FitX + label, row + 6, a.FitWidth - label - 19, 1, White );
            Icon( RowSprite( id, designer.Installed( id ) ), a.FitX + a.FitWidth - 15, row + 3, 12,
                ShipDesigner.IsFitRow( id ) ? EnergyTint : SpaceDraw.Cyan );
        }
        if ( rowCount == 0 )
            _canvas.FitText( "THIS HULL HAS NO FITTINGS HERE", a.FitX + 5, a.SlotY( 0, 1 ) + 6, a.FitWidth - 10, 1, Label );

        float stat = a.StatsX, line = y + 44;
        void Stat( ReadOnlySpan<char> text, Vector4 tint ) {
            _canvas.FitText( text, stat, line, a.StatsWidth, 1, tint );
            line += 17;
        }
        if ( military ) {
            float power = (float)draft.PowerUsed / Math.Max( 1, draft.PowerAvailable );
            var tint = draft.Valid ? ScienceTint : SpaceDraw.Amber;
            _canvas.FitText( $"POWER {draft.PowerUsed}/{draft.PowerAvailable}", stat, line, a.StatsWidth, 1.1f, tint );
            Progress( new( stat, line + 17 ), a.StatsWidth - 4, Math.Clamp( power, 0, 1 ), tint );
            line += 34;
            var motion = FleetSimulation.Flight( hull.Role, draft, fleet.DriveUpgrade );
            Stat( $"HULL {FleetSimulation.MaxHull( hull.Role )} / ARMOR {draft.Armor}", Label );
            Stat( $"SHIELD {draft.Shield}", Label );
            Stat( $"DMG {draft.Damage} / RNG {draft.Range}", White );
            Stat( $"CRUISE {motion.Cruise:F0}", White );
        } else {
            Stat( $"HULL {FleetSimulation.MaxHull( hull.Role )}", Label );
        }
        if ( fleet.TrueScale ) {
            // The true-scale drive the yards would build today, beside the hull as built.
            var drive = fleet.DesignDrive( hull.Role, draft.Fit );
            var stock = fleet.DesignDrive( hull.Role, default );
            double deltaV = drive.FullDeltaV, change = deltaV - stock.FullDeltaV;
            Stat( $"DRY {drive.DryTons:F0} T / PROP {drive.PropellantTons:F0} T", Label );
            if ( drive.CargoCapacity > 0 ) Stat( $"CARGO {drive.CargoCapacity:F0} T", Label );
            Stat( Math.Abs( change ) >= 0.05 ? $"DELTA-V {deltaV:F1} KM/S ({change:+0.0;-0.0})" : $"DELTA-V {deltaV:F1} KM/S",
                change < -0.05 ? SpaceDraw.Amber : ScienceTint );
            Stat( $"ACCEL {drive.FullAcceleration * 1000:F2} M/S2", White );
        }
        if ( Fittings.HasSlot( hull.Role, FitSlot.Gear ) && !military ) Stat( $"WORK RATE {draft.Fit.WorkPercent}%", ScienceTint );
        if ( hull.Role == HullRole.Freighter ) Stat( $"FOOD PER RUN {FleetSimulation.Food.FreighterCargo * draft.Fit.CargoPercent / 100}", ScienceTint );
        Cost( hull.Cost, stat, line + 2 );
        bool saveable = fleet.DesignBlock( designer.Hull, draft ) is null;
        Button( stat, a.ModuleY - 32, a.StatsWidth - 3, "SAVE DESIGN", saveable );
        Button( stat, a.ModuleY - 56, a.StatsWidth - 3, "RESET FIT", true );

        Span<int> ids = stackalloc int[64];
        int total = ShipDesigner.Choices( designer.Role, designer.Slot, ids );
        int offset = designer.Page * ShipDesigner.PageSize;
        int visible = Math.Clamp( total - offset, 0, ShipDesigner.PageSize );
        float cardWidth = a.OptionWidth( Math.Max( 1, visible ) );
        bool fitting = ShipDesigner.IsFitRow( designer.Slot );
        for ( int i = 0; i < visible; ++i ) {
            int id = ids[offset + i];
            var requirement = ShipDesigner.OptionRequirement( designer.Slot, id );
            bool unlocked = requirement is not { } needed || fleet.Researched( needed );
            float left = x + 12 + i * (cardWidth + 5);
            _canvas.Rect( left, a.ModuleY, cardWidth, 43, designer.Option == id ? Active : Well );
            _canvas.FitText( ShipDesigner.OptionName( designer.Slot, id ), left + 4, a.ModuleY + 6, cardWidth - 22, 1, unlocked ? White : Disabled );
            Icon( RowSprite( designer.Slot, id ), left + cardWidth - 16, a.ModuleY + 3, 13, unlocked ? SpaceDraw.Cyan : Disabled );
            if ( !unlocked ) {
                _canvas.FitText( FleetSimulation.Tech( requirement!.Value ).Name, left + 4, a.ModuleY + 22, cardWidth - 8, 0.9f, Disabled );
                continue;
            }
            if ( fitting ) {
                var option = Fittings.Option( ShipDesigner.FitOf( designer.Slot ), id );
                _canvas.FitText( option.Summary, left + 4, a.ModuleY + 19, cardWidth - 8, 0.9f, ScienceTint );
                _canvas.FitText( option.Ore + option.Energy + option.Ticks == 0 ? "NO EXTRA COST" : $"+{option.Ore} ORE / +{option.Energy} ENERGY",
                    left + 4, a.ModuleY + 31, cardWidth - 8, 0.9f, EnergyTint );
                continue;
            }
            var module = GameCatalog.Module( (ModuleSlot)designer.Slot, id );
            string performance = (ModuleSlot)designer.Slot switch {
                ModuleSlot.Weapon => $"{FamilyLabels[(int)module.Family]} {module.Damage} DMG / {module.Range} RNG",
                ModuleSlot.Armor or ModuleSlot.Shield => $"{module.Health} HP",
                ModuleSlot.Power => $"{module.Supply} POWER SUPPLY",
                ModuleSlot.Drive => $"{module.Handling:P0} HANDLING",
                _ => $"{module.Range:+0;-0;0} RANGE / {module.Reload:+0;-0;0} RELOAD"
            };
            _canvas.FitText( performance, left + 4, a.ModuleY + 19, cardWidth - 8, 0.9f, ScienceTint );
            _canvas.FitText( $"{module.Draw} POWER DRAW", left + 4, a.ModuleY + 31, cardWidth - 8, 0.9f, EnergyTint );
        }
        if ( total > ShipDesigner.PageSize ) Button( x + a.Width - 99, a.ModuleY + 48, 86, fitting ? "MORE FITTINGS" : "MORE MODULES", true );
        _canvas.FitText( designer.Message, x + 12, a.ModuleY + 56, a.Width - 116, 1, !military || draft.Valid ? Label : SpaceDraw.Amber );
        if ( designer.Dragging && designer.Option >= 0 && pointer is { } pixel ) {
            var point = Vector2.Clamp( pixel / _canvas.Scale + new Vector2( 12, -14 ), new( 4, 54 ), new( layout.Width - 151, layout.Height - 28 ) );
            _canvas.Overlay = 3;
            _canvas.Rect( point.X, point.Y, 147, 21, Active );
            _canvas.FitText( ShipDesigner.OptionName( designer.Slot, designer.Option ), point.X + 5, point.Y + 7, 137, 1, White );
        }
        _canvas.Overlay = 0;
    }

    private static readonly string[] FamilyLabels = ["ENERGY", "KINETIC", "MISSILE"];

    internal static DesignerHit HitDesigner( Vector2 pixel, int width, int height, ShipDesigner designer ) {
        float scale = HudCanvas.ScaleFor( width, height );
        var p = pixel / scale;
        var a = DesignerArea( new( width / scale, height / scale ) );
        if ( Contains( p, a.X + a.Width - 35, a.Y + 7, 24, 21 ) ) return new( DesignerControl.Close );
        if ( a.Height < DesignerMinHeight ) return default;
        if ( Contains( p, a.X + 10, a.Y + 37, a.TabWidth, 21 ) ) return new( DesignerControl.Tab, 0 );
        if ( Contains( p, a.X + 13 + a.TabWidth, a.Y + 37, a.TabWidth, 21 ) ) return new( DesignerControl.Tab, 1 );
        Span<HullBlueprint> blueprints = stackalloc HullBlueprint[(int)HullBlueprint.Count];
        int hullCount = FleetSimulation.YardHulls( designer.Military, blueprints );
        for ( int i = 0; i < hullCount; ++i )
            if ( Contains( p, a.X + 10, a.Y + 61 + i * 21, a.HullWidth, 19 ) ) return new( DesignerControl.Hull, (int)blueprints[i] );
        Span<int> rows = stackalloc int[ShipDesigner.MaxRows];
        int rowCount = ShipDesigner.Rows( designer.Hull, designer.TrueScale, rows );
        for ( int i = 0; i < rowCount; ++i )
            if ( Contains( p, a.FitX, a.SlotY( i, rowCount ), a.FitWidth, 18 ) ) return new( DesignerControl.Slot, rows[i] );
        Span<int> ids = stackalloc int[64];
        int total = ShipDesigner.Choices( designer.Role, designer.Slot, ids );
        if ( total > ShipDesigner.PageSize && Contains( p, a.X + a.Width - 99, a.ModuleY + 48, 86, 21 ) ) return new( DesignerControl.NextPage );
        int offset = designer.Page * ShipDesigner.PageSize;
        int count = Math.Clamp( total - offset, 0, ShipDesigner.PageSize );
        float cardWidth = a.OptionWidth( Math.Max( 1, count ) );
        for ( int i = 0; i < count; ++i )
            if ( Contains( p, a.X + 12 + i * (cardWidth + 5), a.ModuleY, cardWidth, 43 ) ) return new( DesignerControl.Module, ids[offset + i] );
        if ( Contains( p, a.StatsX, a.ModuleY - 32, a.StatsWidth - 3, 21 ) ) return new( DesignerControl.Save );
        if ( Contains( p, a.StatsX, a.ModuleY - 56, a.StatsWidth - 3, 21 ) ) return new( DesignerControl.Reset );
        return default;
    }
}
