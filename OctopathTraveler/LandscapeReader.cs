using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace OctopathTraveler
{
    /// <summary>
    /// The sculpted terrain (UE Landscape) of a level, from the cooked collision of each landscape component: a PhysX
    /// height field of rows × columns samples. Fields use it for the grass around the map editor's paths, and some
    /// chests are only reached across it.
    /// </summary>
    static class LandscapeReader
    {
        private static readonly byte[] Magic = { (byte)'N', (byte)'X', (byte)'S', 1, (byte)'H', (byte)'F', (byte)'H', (byte)'F' };
        private const int HoleMaterial = 127; // PxHeightFieldMaterial::eHOLE
        private const float ZScale = 1f / 128; // LANDSCAPE_ZSCALE

        /// <summary>One triangle mesh per landscape component, in world coordinates, without its holes.</summary>
        public static List<(float[] Xs, float[] Ys, float[] Zs, int[] Idx)> Read(UPackage pkg, LevelTransform transforms)
        {
            var result = new List<(float[], float[], float[], int[])>();
            for (int i = 0; i < pkg.Exports.Count; i++)
            {
                if (pkg.ClassName(i) != "LandscapeHeightfieldCollisionComponent") continue;
                try
                {
                    var (props, tail) = pkg.ReadExportWithTail(i);
                    if (ReadComponent(props, tail, transforms.World(i, props)) is { } mesh) result.Add(mesh);
                }
                catch (Exception)
                {
                    // skip this component
                }
            }
            return result;
        }

        /// <summary>
        /// The painted foliage of a level (forest clumps, trees, grass): per foliage component, its mesh and the world
        /// placement of every instance, as a function local → world.
        /// </summary>
        public static List<(string Name, string Path, JsonObject Props, List<Func<double, double, double, (double X, double Y, double Z)>> Instances)> ReadFoliage(UPackage pkg, LevelTransform transforms)
        {
            var result = new List<(string, string, JsonObject, List<Func<double, double, double, (double, double, double)>>)>();
            for (int i = 0; i < pkg.Exports.Count; i++)
            {
                if (pkg.ClassName(i) != "FoliageInstancedStaticMeshComponent") continue;
                try
                {
                    var (props, tail) = pkg.ReadExportWithTail(i);
                    if (props["StaticMesh"] is not JsonValue mv) continue;
                    int mi = mv.GetValue<int>();
                    var path = pkg.ImportPackage(mi);
                    if (path == null || !path.StartsWith("/Game/", StringComparison.Ordinal)) continue;
                    // PerInstanceSMData: element size (80: a 4×4 matrix and the light / shadow map biases), count, records
                    int at = -1;
                    for (int o = 0; o + 8 <= Math.Min(tail.Length, 64); o += 4)
                        if (BitConverter.ToInt32(tail, o) == 80 && BitConverter.ToInt32(tail, o + 4) is int n && n > 0 && o + 8 + (long)n * 80 <= tail.Length) { at = o; break; }
                    if (at < 0) continue;
                    int count = BitConverter.ToInt32(tail, at + 4);
                    var place = transforms.World(i, props);
                    var instances = new List<Func<double, double, double, (double, double, double)>>(count);
                    for (int k = 0; k < count; k++)
                    {
                        var m = new double[16];
                        for (int e = 0; e < 16; e++) m[e] = BitConverter.ToSingle(tail, at + 8 + k * 80 + e * 4);
                        // UE matrices are row-vector: world = v · M (translation in the last row)
                        instances.Add((x, y, z) => place.Apply(x * m[0] + y * m[4] + z * m[8] + m[12], x * m[1] + y * m[5] + z * m[9] + m[13], x * m[2] + y * m[6] + z * m[10] + m[14]));
                    }
                    result.Add((pkg.RefName(mi), path, props, instances));
                }
                catch (Exception)
                {
                    // skip this component
                }
            }
            return result;
        }

        private static (float[], float[], float[], int[])? ReadComponent(JsonObject props, byte[] data, LevelTransform.Placement place)
        {
            int at = data.AsSpan().IndexOf(Magic);
            if (at < 0 || at + 86 > data.Length) return null;
            int rows = BitConverter.ToInt32(data, at + 12), cols = BitConverter.ToInt32(data, at + 16);
            int count = BitConverter.ToInt32(data, at + 74);
            int samples = at + 86;
            if (rows < 2 || cols < 2 || rows > 1024 || cols > 1024 || count != rows * cols || samples + count * 4 > data.Length) return null;
            float scale = props["CollisionScale"] is JsonValue cs ? cs.GetValue<float>() : 1;

            var xs = new float[count];
            var ys = new float[count];
            var zs = new float[count];
            var hole = new bool[count];
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                int k = r * cols + c, s = samples + k * 4;
                // UE cooks the heights with the axes swapped: sample (row, col) is the landscape's (X = last - row, Y = col)
                var (x, y, z) = place.Apply((rows - 1 - r) * scale, c * scale, BitConverter.ToInt16(data, s) * ZScale);
                xs[k] = (float)x; ys[k] = (float)y; zs[k] = (float)z;
                hole[k] = (data[s + 2] & 0x7F) == HoleMaterial;
            }
            var idx = new List<int>((rows - 1) * (cols - 1) * 6);
            for (int r = 0; r + 1 < rows; r++)
            for (int c = 0; c + 1 < cols; c++)
            {
                int k = r * cols + c;
                if (hole[k]) continue;
                idx.AddRange(new[] { k, k + 1, k + cols, k + 1, k + cols + 1, k + cols });
            }
            return idx.Count == 0 ? null : (xs, ys, zs, idx.ToArray());
        }
    }
}
