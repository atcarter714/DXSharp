namespace FleetBattler;

// Per-body planet sites as structure-of-arrays: surveys, facility deadlines, construction crews, upgrades and damage.
// A deadline is the tick a facility comes online (0 when none is built or ordered). The per-site columns hold one entry
// per body and facility, at Slot( body, facility ). The store holds data only; the economy phases change it.
internal sealed class SiteStore {
    internal const int FacilityCount = (int)PlanetFacility.Hydroponics + 1;

    // One row of deadlines per facility, indexed by body.
    private readonly int[][] _deadlines;
    // Survey progress per body, and the squad or ship assigned to survey it.
    internal readonly int[] Survey;
    internal readonly FleetSelection?[] SurveyUnits;
    // On the frontier: the orbital angle in radians the survey unit has swept around each body, and the find each
    // completed survey turned up, as one more than its index in the body class's survey profile (0 for none).
    internal readonly float[] SurveySweep;
    internal readonly byte[] Finds;
    internal readonly ConstructionSite[] Construction;
    // Tick an upgrade finishes, and damage taken (0 to 100) per site.
    internal readonly int[] Upgrades;
    internal readonly byte[] Damage;

    internal SiteStore( int bodies ) {
        _deadlines = new int[FacilityCount][];
        for ( int facility = 0; facility < FacilityCount; ++facility ) _deadlines[facility] = new int[bodies];
        Survey = new int[bodies];
        SurveyUnits = new FleetSelection?[bodies];
        SurveySweep = new float[bodies];
        Finds = new byte[bodies];
        Construction = new ConstructionSite[bodies * FacilityCount];
        Upgrades = new int[bodies * FacilityCount];
        Damage = new byte[bodies * FacilityCount];
    }

    // The deadline row of one facility, indexed by body.
    internal int[] this[PlanetFacility facility] => _deadlines[(int)facility];

    // Whether a facility at a body is built and online at tick.
    internal bool Online( PlanetFacility facility, int body, int tick ) {
        int deadline = _deadlines[(int)facility][body];
        return deadline > 0 && deadline <= tick;
    }

    // How many bodies have this facility online at tick.
    internal int OnlineCount( PlanetFacility facility, int tick ) {
        int count = 0;
        foreach ( int deadline in _deadlines[(int)facility] )
            if ( deadline > 0 && deadline <= tick ) ++count;
        return count;
    }

    internal static int Slot( int body, PlanetFacility facility ) => body * FacilityCount + (int)facility;
}
