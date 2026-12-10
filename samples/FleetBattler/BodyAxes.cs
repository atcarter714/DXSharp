using System.Globalization;
using System.Numerics;
using System.Text;

namespace FleetBattler;

// Which way each body's axis points and how its own frame sits in the world, so planets, moons and rings are drawn as
// solid bodies seen from wherever the camera is rather than as discs that always face it.
//
// World space has the orbital plane at y = 0, and every orbit runs from +x toward +z. Seen from +y that is clockwise,
// so the system's north, the side the planets orbit counterclockwise around, is -y: the camera looks at the plane from
// the south. A body's north pole leans AxialTilt away from that north, toward the ecliptic longitude PoleLongitude,
// counted from +x in the direction the planets move. A body with positive rotationHours turns counterclockwise seen
// from above its pole.
//
// The shaders build each body's frame from this table (SurfacePoles) and its spin. Frame here is the same construction
// for the CPU, so tests can check what the shaders draw.
internal static class BodyAxes {
    internal static readonly Vector3 North = -Vector3.UnitY;

    // The north pole of a body with this tilt and lean, both in radians.
    internal static Vector3 Pole( float tilt, float longitude ) {
        var (sine, cosine) = MathF.SinCos( tilt );
        var (across, along) = MathF.SinCos( longitude );
        return Vector3.Normalize( North * cosine + new Vector3( along, 0, across ) * sine );
    }

    // A body's axes in world space at this spin: x and z on its equator, y through its north pole. Longitude 0 lies along
    // +z of the frame and east along +x, so a body-fixed point turns with spin. The helper axis is any one not near the
    // pole; it only fixes where longitude 0 starts.
    internal static (Vector3 X, Vector3 Y, Vector3 Z) Frame( Vector3 pole, float spin ) {
        var helper = MathF.Abs( pole.Z ) < .9f ? Vector3.UnitZ : Vector3.UnitX;
        var x0 = Vector3.Normalize( Vector3.Cross( helper, pole ) );
        var z0 = Vector3.Cross( x0, pole );
        var (s, c) = MathF.SinCos( spin );
        return (x0 * c - z0 * s, pole, z0 * c + x0 * s);
    }

    // The table of north poles the body shaders read by surface slot: each Sol body's own, then each archetype's tilt
    // leaning toward longitude 0 with w = 1, which tells the shader to turn the lean by the generated system's seed so
    // two worlds of one archetype don't lean the same way. Slot 0, the Sun, is drawn as a star and never reads it.
    internal static string Hlsl( SurfaceCatalog surfaces ) {
        var text = new StringBuilder( 4 * 1024 );
        text.Append( "static const float4 SurfacePoles[" ).Append( SurfaceCatalog.SlotCount ).Append( "] = {\n" );
        for ( int slot = 0; slot < SurfaceCatalog.SlotCount; ++slot ) {
            int filled = Math.Min( slot, surfaces.Count - 1 );
            bool archetype = filled >= CelestialSystem.BodyCount;
            var pole = archetype ? Pole( surfaces[filled].AxialTilt, 0 ) : SolarCatalog.Get( filled ).Pole;
            text.Append( slot == 0 ? "    " : ",\n    " ).Append( "float4(" ).Append( Number( pole.X ) ).Append( ',' )
                .Append( Number( pole.Y ) ).Append( ',' ).Append( Number( pole.Z ) ).Append( ',' ).Append( archetype ? '1' : '0' ).Append( ')' );
        }
        text.Append( "\n};\n" );
        return text.ToString( );

        static string Number( float value ) => value.ToString( "0.0#####", CultureInfo.InvariantCulture );
    }
}

// The camera's axes in world space: right and up across the screen, toward the eye out of it. Together they turn a
// world direction into the view's (x right, y up, z toward the eye), the frame the body shaders shade in.
internal readonly record struct ViewAxes( Vector3 Right, Vector3 Up, Vector3 Toward ) {
    // From a view matrix in System.Numerics' row-vector layout, whose columns are the camera's axes.
    internal static ViewAxes Of( Matrix4x4 view ) =>
        new( new( view.M11, view.M21, view.M31 ), new( view.M12, view.M22, view.M32 ), new( view.M13, view.M23, view.M33 ) );

    internal Vector3 Project( Vector3 world ) {
        var render = new Vector3( world.X, world.Z, world.Y );
        return new( Vector3.Dot( render, Right ), Vector3.Dot( render, Up ), Vector3.Dot( render, Toward ) );
    }
}
