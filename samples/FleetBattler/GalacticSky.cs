using System.Globalization;
using System.Numerics;

namespace FleetBattler;

// Where the Milky Way lies in a system's sky. The galaxy's disc crosses every sky as a band, and how that band sits
// against a system's orbital plane is fixed by how the system happens to be tilted in the galaxy. For Sol that is
// measured: the galactic plane leans about 60 degrees to the ecliptic, its north pole at ecliptic longitude 180.02 and
// latitude +29.81, and the galactic centre, in Sagittarius, at longitude 266.84 and latitude -5.54 (J2000). Proxima and
// the other near stars see the same sky to within a hair, so they share it. A generated system turns the band by its
// surface seed, so no two frontier systems show the same sky.
//
// Directions use BodyAxes' world: the orbital plane at y = 0, longitude counted from +x toward +z, the way the planets
// move, and the system's north at -y. The backdrop shader builds the same frame from the constants Hlsl writes, and
// GalacticFrame there mirrors Frame here, so tests can check what the sky shows.
internal static class GalacticSky {
    private const float Degrees = MathF.PI / 180;
    internal const float PoleLongitude = 180.02f * Degrees, PoleLatitude = 29.81f * Degrees;
    internal const float CenterLongitude = 266.84f * Degrees, CenterLatitude = -5.54f * Degrees;

    // A direction from its ecliptic longitude and latitude, in radians.
    internal static Vector3 Ecliptic( float longitude, float latitude ) {
        var (across, along) = MathF.SinCos( longitude );
        var (up, flat) = MathF.SinCos( latitude );
        return new Vector3( along, 0, across ) * flat + BodyAxes.North * up;
    }

    // Sol's galactic north pole and centre, the centre made exactly square to the pole.
    internal static Vector3 Pole => Ecliptic( PoleLongitude, PoleLatitude );
    internal static Vector3 Center {
        get {
            var pole = Pole;
            var center = Ecliptic( CenterLongitude, CenterLatitude );
            return Vector3.Normalize( center - pole * Vector3.Dot( center, pole ) );
        }
    }

    // The galaxy's pole and centre seen from a system with this surface seed, a fraction in 0..1; Sol's seed is 0. The
    // band turns about the system's north by the whole seed, then tips about +x by up to 40 degrees either way.
    internal static (Vector3 Pole, Vector3 Center) Frame( float seed ) {
        var pole = Pole;
        var center = Center;
        if ( seed == 0 ) return (pole, center);
        float turn = seed * MathF.Tau, tip = (Frac( seed * 7.31f ) - .5f) * 1.4f;
        return (Turn( Turn( pole, BodyAxes.North, turn ), Vector3.UnitX, tip ),
                Turn( Turn( center, BodyAxes.North, turn ), Vector3.UnitX, tip ));

        static float Frac( float value ) => value - MathF.Floor( value );
    }

    // Rodrigues' rotation of v about a unit axis.
    internal static Vector3 Turn( Vector3 v, Vector3 axis, float angle ) {
        var (s, c) = MathF.SinCos( angle );
        return v * c + Vector3.Cross( axis, v ) * s + axis * (Vector3.Dot( axis, v ) * (1 - c));
    }

    // Sol's pole and centre as shader constants, and GalacticFrame, the shader's copy of Frame.
    internal static string Hlsl {
        get {
            var pole = Pole;
            var center = Center;
            return $$"""
                static const float3 GalacticPole = float3({{Number( pole.X )}},{{Number( pole.Y )}},{{Number( pole.Z )}});
                static const float3 GalacticCenter = float3({{Number( center.X )}},{{Number( center.Y )}},{{Number( center.Z )}});

                float3 TurnAbout(float3 v, float3 axis, float angle) {
                    float s, c;
                    sincos(angle, s, c);
                    return v * c + cross(axis, v) * s + axis * (dot(axis, v) * (1 - c));
                }

                // The galaxy's pole in row 0 and its centre in row 1, for a system with this surface seed.
                float2x3 GalacticFrame(float seed) {
                    if (seed == 0) return float2x3(GalacticPole, GalacticCenter);
                    float turn = seed * 6.2831853, tip = (frac(seed * 7.31) - .5) * 1.4;
                    float3 north = float3(0,-1,0), x = float3(1,0,0);
                    return float2x3(TurnAbout(TurnAbout(GalacticPole, north, turn), x, tip),
                                    TurnAbout(TurnAbout(GalacticCenter, north, turn), x, tip));
                }

                """;
        }
    }

    private static string Number( float value ) => value.ToString( "0.0######", CultureInfo.InvariantCulture );
}
