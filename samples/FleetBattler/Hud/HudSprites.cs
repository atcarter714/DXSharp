using DXSharp.Graphics;
using StbImageSharp;

namespace FleetBattler;

// The HUD's icon sheet, Art/HudIcons.png, which Art/HudIcons.py draws. The order here is the order of its ICONS list.
// The HudIcon names come first, in HudIcon's own order, so a HudIcon converts straight to its sprite.
internal enum HudSprite {
    Ore, Energy, Science, Colony, Design, Orders, Log, Merge, Split, Yard, Build, Repair, Retreat, Health, Ship, Chart,
    Route, Signal, Rally, Launch, Crew, Play, Pause, Flyby, Target, Link, Food, Population,
    // Structures, in PlanetFacility order; the shipyard uses Yard above.
    Mine, Lab, Depot, Solar, Habitat, Observatory, Skimmer, SurfaceStore, OrbitalStore, Soletta, Platform,
    MassDriver, Hydroponics, Greenhouse, Bioreactor, Datacenter, ComputeStation,
    // Ship modules and supplies.
    Kinetic, Missile, Laser, Armor, Shield, Computer, Drive, Propellant,
    Count
}

// The sheet holds each icon three times, at 64, 32 and 16 pixels, in strips of 16 icons a row, so small icons are drawn
// from art made for their size rather than shrunk; HudRenderer's pixel shader picks the strip from the icon's size on screen.
internal static class HudSprites {
    internal const int Columns = 16, Width = 1024, Height = 448;

    internal static HudSprite For( HudIcon icon ) => (HudSprite)(int)icon;

    internal static HudSprite For( PlanetFacility facility ) => facility switch {
        PlanetFacility.Mine => HudSprite.Mine, PlanetFacility.Lab => HudSprite.Lab, PlanetFacility.Depot => HudSprite.Depot,
        PlanetFacility.Yard => HudSprite.Yard, PlanetFacility.Solar => HudSprite.Solar, PlanetFacility.Habitat => HudSprite.Habitat,
        PlanetFacility.Observatory => HudSprite.Observatory, PlanetFacility.Skimmer => HudSprite.Skimmer,
        PlanetFacility.SurfaceStore => HudSprite.SurfaceStore, PlanetFacility.OrbitalStore => HudSprite.OrbitalStore,
        PlanetFacility.SurfaceReactor => HudSprite.Solar, PlanetFacility.Soletta => HudSprite.Soletta, PlanetFacility.Platform => HudSprite.Platform,
        PlanetFacility.MassDriver => HudSprite.MassDriver, PlanetFacility.Hydroponics => HudSprite.Hydroponics,
        PlanetFacility.Greenhouse => HudSprite.Greenhouse, PlanetFacility.Bioreactor => HudSprite.Bioreactor,
        PlanetFacility.ComputeStation => HudSprite.ComputeStation,
        _ => HudSprite.Datacenter
    };

    internal static HudSprite For( WeaponFamily family ) => family switch {
        WeaponFamily.Kinetic => HudSprite.Kinetic, WeaponFamily.Missile => HudSprite.Missile, _ => HudSprite.Laser
    };

    // A module slot's icon; the weapon slot shows the family of the weapon fitted there.
    internal static HudSprite For( ModuleSlot slot, WeaponFamily weapon ) => slot switch {
        ModuleSlot.Weapon => For( weapon ), ModuleSlot.Armor => HudSprite.Armor, ModuleSlot.Shield => HudSprite.Shield,
        ModuleSlot.Computer => HudSprite.Computer, ModuleSlot.Power => HudSprite.Energy, _ => HudSprite.Drive
    };

    internal static HudSprite For( FitSlot slot ) => slot switch {
        FitSlot.Tanks => HudSprite.Propellant, FitSlot.Engine => HudSprite.Drive, FitSlot.Hold => HudSprite.Depot, _ => HudSprite.Build
    };

    // The colour a structure's icon takes: what it makes or does.
    internal static SiteRole Role( PlanetFacility facility ) => facility switch {
        PlanetFacility.Mine or PlanetFacility.Skimmer or PlanetFacility.MassDriver => SiteRole.Ore,
        PlanetFacility.Solar or PlanetFacility.Soletta or PlanetFacility.SurfaceReactor => SiteRole.Energy,
        PlanetFacility.Lab or PlanetFacility.Observatory or PlanetFacility.Datacenter or PlanetFacility.ComputeStation => SiteRole.Science,
        PlanetFacility.Hydroponics or PlanetFacility.Greenhouse or PlanetFacility.Bioreactor => SiteRole.Food,
        PlanetFacility.Habitat => SiteRole.People,
        PlanetFacility.Platform => SiteRole.Defense,
        _ => SiteRole.Logistics
    };

    internal static SampledTexture2D Load( HudTextures textures, GraphicsCommandList commands ) {
        using var stream = File.OpenRead( Path.Combine( AppContext.BaseDirectory, "Art", "HudIcons.png" ) );
        var image = ImageResult.FromStream( stream, ColorComponents.RedGreenBlueAlpha );
        if ( image.Width != Width || image.Height != Height )
            throw new InvalidDataException( $"Art/HudIcons.png must be {Width} by {Height}; run Art/HudIcons.py to redraw it." );
        return textures.Upload( commands, image.Width, image.Height, image.Data, srgb: false );
    }
}

internal enum SiteRole { Ore, Energy, Science, Food, People, Defense, Logistics }
