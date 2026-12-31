using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace OctopathTraveler
{
    /// <summary>
    /// World placement of a level's scene components. A component's Relative* values are relative to the component it
    /// is attached to (AttachParent), e.g. the pieces a blueprint's construction script lays out (decks, bridges) are
    /// relative to the blueprint actor's root: the chain is followed up to the level.
    /// </summary>
    sealed class LevelTransform
    {
        private readonly UPackage _pkg;
        private readonly Dictionary<int, JsonObject?> _props = new();
        private readonly Dictionary<int, Placement> _world = new();

        public LevelTransform(UPackage pkg) => _pkg = pkg;

        /// <summary>Location, rotation (row-major 3×3, world = M · local) and scale.</summary>
        public readonly record struct Placement(double TX, double TY, double TZ, double[] M, double SX, double SY, double SZ)
        {
            /// <summary>Heading in degrees (the rotation of the X axis around Z).</summary>
            public double Yaw => Math.Atan2(M[3], M[0]) * 180 / Math.PI;

            public (double X, double Y, double Z) Apply(double x, double y, double z)
            {
                x *= SX; y *= SY; z *= SZ;
                return (TX + M[0] * x + M[1] * y + M[2] * z, TY + M[3] * x + M[4] * y + M[5] * z, TZ + M[6] * x + M[7] * y + M[8] * z);
            }
        }

        /// <summary>World placement of the component with these properties (read from export <paramref name="exportIndex"/>).</summary>
        public Placement World(int exportIndex, JsonObject props) => World(exportIndex, props, 0);

        private Placement World(int exportIndex, JsonObject props, int depth)
        {
            if (exportIndex >= 0 && _world.TryGetValue(exportIndex, out var known)) return known;
            var local = Local(props);
            var result = local;
            // AttachParent: export index + 1
            if (depth < 16 && props["AttachParent"] is JsonValue ap && ap.GetValue<int>() is int pi && pi > 0 && pi - 1 != exportIndex
                && Props(pi - 1) is { } parentProps)
            {
                var parent = World(pi - 1, parentProps, depth + 1);
                var (x, y, z) = parent.Apply(local.TX, local.TY, local.TZ);
                result = new Placement(x, y, z, Multiply(parent.M, local.M), parent.SX * local.SX, parent.SY * local.SY, parent.SZ * local.SZ);
            }
            if (exportIndex >= 0) _world[exportIndex] = result;
            return result;
        }

        private JsonObject? Props(int exportIndex)
        {
            if (_props.TryGetValue(exportIndex, out var p)) return p;
            try { p = exportIndex < _pkg.Exports.Count ? _pkg.ReadExport(exportIndex) : null; }
            catch (Exception) { p = null; }
            return _props[exportIndex] = p;
        }

        private static Placement Local(JsonObject props)
        {
            double tx = 0, ty = 0, tz = 0, pitch = 0, yaw = 0, roll = 0, sx = 1, sy = 1, sz = 1;
            if (props["RelativeLocation"] is JsonArray l) { tx = F(l[0]); ty = F(l[1]); tz = F(l[2]); }
            if (props["RelativeRotation"] is JsonArray r) { pitch = F(r[0]); yaw = F(r[1]); roll = F(r[2]); }
            if (props["RelativeScale3D"] is JsonArray s) { sx = F(s[0]); sy = F(s[1]); sz = F(s[2]); }
            return new Placement(tx, ty, tz, Rotation(pitch, yaw, roll), sx, sy, sz);
        }

        private static double F(JsonNode? n) => n!.GetValue<float>();

        /// <summary>UE rotator (degrees) → 3×3 matrix, row-major, world = M · local.</summary>
        public static double[] Rotation(double pitchD, double yawD, double rollD)
        {
            double p = pitchD * Math.PI / 180, y = yawD * Math.PI / 180, r = rollD * Math.PI / 180;
            double sp = Math.Sin(p), cp = Math.Cos(p), sy = Math.Sin(y), cy = Math.Cos(y), sr = Math.Sin(r), cr = Math.Cos(r);
            double[] xa = { cp * cy, cp * sy, sp };
            double[] ya = { sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, -sr * cp };
            double[] za = { -(cr * sp * cy + sr * sy), cy * sr - cr * sp * sy, cr * cp };
            return new[] { xa[0], ya[0], za[0], xa[1], ya[1], za[1], xa[2], ya[2], za[2] };
        }

        private static double[] Multiply(double[] a, double[] b)
        {
            var m = new double[9];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    m[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
            return m;
        }
    }
}
