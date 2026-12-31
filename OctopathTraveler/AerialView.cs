using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace OctopathTraveler
{
    /// <summary>
    /// The level seen from straight above with the game's own textures: every visible static mesh of the level
    /// (ground, cliffs, bridges, stairs, props...), drawn with the base texture of its material, a simple light and a
    /// depth buffer. Gives a picture that looks like the game, for the plans. Pure computation (any thread).
    /// </summary>
    static class AerialView
    {
        private sealed class Tex
        {
            public int W, H;
            public uint[] Px = Array.Empty<uint>();
            public bool Alpha;
        }

        private sealed class Mesh
        {
            public float[] X = Array.Empty<float>(), Y = Array.Empty<float>(), Z = Array.Empty<float>();
            public float[] U = Array.Empty<float>(), V = Array.Empty<float>();
            public int[] Idx = Array.Empty<int>();
        }

        public const uint Empty = 0;

        private static readonly Dictionary<string, Tex?> TexCache = new();
        private static readonly Dictionary<string, Mesh?> MeshCache = new();
        private static readonly Dictionary<string, string?> MatCache = new();
        private static readonly object Lock = new();

        /// <summary>
        /// Top colour (ARGB, 0 = nothing) and height of every pixel of the plan, and the colour of the highest surface
        /// at most <paramref name="cap"/> high (the floor under roofs, trees and ledges), or null when nothing could be drawn.
        /// </summary>
        public static (uint[] Color, float[] Depth, uint[] Floor)? Render(GamePak pak, string umap, GamePlanInfo info, float[] cap)
        {
            lock (Lock)
            {
                try
                {
                    return RenderLocked(pak, umap, info, cap);
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        private static (uint[] Color, float[] Depth, uint[] Floor)? RenderLocked(GamePak pak, string umap, GamePlanInfo info, float[] cap)
        {
            var asset = pak.TryRead(umap);
            var exp = pak.TryRead(Path.ChangeExtension(umap, ".uexp"));
            if (asset == null || exp == null) return null;
            var pkg = new UPackage(asset, exp);
            int w = info.Width, h = info.Height;
            var color = new uint[w * h];
            var depth = new float[w * h];
            Array.Fill(depth, float.MinValue);
            var floor = new uint[w * h];
            var floorDepth = new float[w * h];
            Array.Fill(floorDepth, float.MinValue);
            var buffers = new Buffers(color, depth, floor, floorDepth, cap);
            var transforms = new LevelTransform(pkg);
            int drawn = 0;

            // the sculpted terrain (grass of the fields, sand of the deserts...), in a plain tone of the region
            var terrain = LandscapeReader.Read(pkg, transforms);
            if (terrain.Count > 0)
            {
                uint plain = TerrainTone(Path.GetFileNameWithoutExtension(umap));
                var dummy = new Mesh();
                foreach (var (xs, ys, zs, idx) in terrain)
                {
                    int n = xs.Length;
                    var px = new float[n];
                    var py = new float[n];
                    for (int v = 0; v < n; v++)
                    {
                        var pixel = info.ToPixel(xs[v], ys[v]);
                        px[v] = (float)pixel.X;
                        py[v] = (float)pixel.Y;
                    }
                    if (!Overlaps(px, py, w, h)) continue;
                    drawn++;
                    for (int t = 0; t + 2 < idx.Length; t += 3)
                    {
                        int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                        double shade = Shade(px, py, zs, a, b, c, info.Scale);
                        if (double.IsNaN(shade)) continue;
                        Triangle(px, py, zs, dummy, a, b, c, null, false, false, TerrainAlpha, plain, shade, buffers, w, h);
                    }
                }
            }

            // first what you see, then the walkable collision pieces (stairs, slopes, covers…) whose visible mesh lives in a
            // blueprint and isn't in the level: drawn in a stone tone only where nothing visible covers them
            for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < pkg.Exports.Count; i++)
            {
                if (pkg.ClassName(i) != "StaticMeshComponent") continue;
                JsonObject p;
                try { p = pkg.ReadExport(i); }
                catch (Exception) { continue; }
                if (p["StaticMesh"] is not JsonValue meshRef) continue;
                int mi = meshRef.GetValue<int>();
                var name = pkg.RefName(mi);
                var path = pkg.ImportPackage(mi);
                if (path == null || !path.StartsWith("/Game/", StringComparison.Ordinal)) continue;
                bool fallback = pass == 1;
                if (fallback ? !WalkableCollision(name) : Skip(name)) continue;
                if (!fallback && p["bHiddenInGame"] is JsonValue hidden && hidden.GetValue<bool>()) continue;
                if (!fallback && p["bVisible"] is JsonValue visible && !visible.GetValue<bool>()) continue;
                var mesh = LoadMesh(pak, path);
                if (mesh == null) continue;

                Tex? tex = null;
                if (!fallback)
                {
                    string? material = null;
                    if (p["OverrideMaterials"] is JsonArray overrides && overrides.Count > 0 && overrides[0] is JsonValue ov && ov.GetValue<int>() is int oi && oi < 0)
                        material = pkg.ImportPackage(oi);
                    material ??= MeshMaterial(pak, path);
                    var texPath = material != null ? MaterialTexture(pak, material, 0) : null;
                    tex = texPath != null ? LoadTex(pak, texPath) : null;
                }

                // world placement: pieces laid out by a blueprint (decks, bridges) are relative to the blueprint's root
                var place = transforms.World(i, p);
                // the map editor's ground chunks are solid: their textures' alpha is a blend mask, not a cut-out
                // (so are the floors and whole rooms of the interiors)
                bool cutout = !name.StartsWith("KSMapEditorBP", StringComparison.Ordinal) && !SolidFloors.Any(f => name.Contains(f, StringComparison.Ordinal));
                // wooden stairs and decks laid out by a blueprint (only their collision is here): brown like the other decks
                bool bridge = IsBridge(name) || fallback && name.Contains("Wood", StringComparison.Ordinal);
                int n = mesh.X.Length;
                var px = new float[n];
                var py = new float[n];
                var pz = new float[n];
                bool inside = false;
                for (int v = 0; v < n; v++)
                {
                    var (wx, wy, wz) = place.Apply(mesh.X[v], mesh.Y[v], mesh.Z[v]);
                    pz[v] = (float)wz;
                    var pixel = info.ToPixel(wx, wy);
                    px[v] = (float)pixel.X;
                    py[v] = (float)pixel.Y;
                    inside |= px[v] >= 0 && py[v] >= 0 && px[v] < w && py[v] < h;
                }
                if (!inside && !Overlaps(px, py, w, h)) continue;
                drawn++;
                uint mark = bridge ? BridgeAlpha : fallback ? PlainAlpha : 0xFF000000;
                uint plain = fallback ? (bridge ? 0xFF7C7060u : 0xFF9C968Au) : 0xFF8A8478u;
                // the Co_Com_F_Chip_Y plates are invisible slabs stacked up to tens of metres over open rooms: they
                // fill the floor, but they cover no path (the other chips over a path are the cover of a real tunnel)
                bool noCover = fallback && name.Contains("_F_Chip_Y", StringComparison.Ordinal);
                // seen from above, the faces looking down (ceilings, the underside of balconies) are their back: not drawn
                double facing = place.SX * place.SY * place.SZ < 0 ? -1 : 1;
                for (int t = 0; t + 2 < mesh.Idx.Length; t += 3)
                {
                    int a = mesh.Idx[t], b = mesh.Idx[t + 1], c = mesh.Idx[t + 2];
                    if (!fallback && facing * ((px[b] - px[a]) * (double)(py[c] - py[a]) - (py[b] - py[a]) * (double)(px[c] - px[a])) > 1e-6) continue;
                    double shade = Shade(px, py, pz, a, b, c, info.Scale, fallback ? 0.3 : -1); // collision pieces: only the walkable faces
                    if (double.IsNaN(shade)) continue;
                    Triangle(px, py, pz, mesh, a, b, c, tex, cutout, fallback, mark, plain, shade, buffers, w, h, noCover);
                }
            }
            return drawn == 0 ? null : (color, depth, floor);
        }

        /// <summary>Brightness of a face lit from the top left; NaN when degenerate or steeper than <paramref name="minNz"/>.</summary>
        private static double Shade(float[] px, float[] py, float[] pz, int a, int b, int c, double scale, double minNz = -1)
        {
            double ux = px[b] - px[a], uy = py[b] - py[a], uz = (pz[b] - pz[a]) * scale;
            double vx = px[c] - px[a], vy = py[c] - py[a], vz = (pz[c] - pz[a]) * scale;
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len < 1e-9) return double.NaN;
            nx /= len; ny /= len; nz /= len;
            if (nz < 0) { nx = -nx; ny = -ny; nz = -nz; }
            if (nz < minNz) return double.NaN;
            return 0.5 + 0.6 * Math.Max(0, nx * -0.35 + ny * -0.35 + nz * 0.87);
        }

        /// <summary>Pixels of the sculpted terrain carry this alpha, so the plan can keep their colour (the grass).</summary>
        public const uint TerrainAlpha = 0xFD000000;

        /// <summary>Pixels of collision pieces (ramps, stairs) without a visible mesh carry this alpha: a plain tone, no texture.</summary>
        public const uint PlainAlpha = 0xFC000000;

        public static bool IsPlainPixel(uint c) => c != Empty && (c & 0xFF000000) == PlainAlpha;

        public static bool IsTerrainPixel(uint c) => c != Empty && (c & 0xFF000000) == TerrainAlpha;

        /// <summary>The terrain's tone by the region in the level's name: sand, snow, rock, else grass.</summary>
        private static uint TerrainTone(string level) =>
            level.Contains("Desert", StringComparison.Ordinal) ? 0xFFD9C08Au
            : level.Contains("Snow", StringComparison.Ordinal) || level.Contains("Ice", StringComparison.Ordinal) ? 0xFFDCE4EAu
            : level.Contains("Cave", StringComparison.Ordinal) || level.Contains("Ruins", StringComparison.Ordinal) ? 0xFF8A8478u
            : 0xFF6F9448u;

        private static readonly string[] SolidFloors = { "Floor", "_Room", "_1F", "_2F", "Coliseum_In", "Coliseum_Entrance", "Daiseido_Main", "Pub_Desert_MB" };

        private static readonly string[] WalkablePieces = { "Slope", "_F_Chip", "Stairs", "Cover", "Bridge", "Deck", "Terrain" };

        private static bool WalkableCollision(string name) =>
            name.StartsWith("Co_", StringComparison.Ordinal) && WalkablePieces.Any(piece => name.Contains(piece, StringComparison.Ordinal));
        /// <summary>Pixels of bridges, piers and wooden decks carry this alpha, so the plan can draw them in brown.</summary>
        public const uint BridgeAlpha = 0xFE000000;

        public static bool IsBridgePixel(uint c) => c != Empty && (c & 0xFF000000) == BridgeAlpha;

        private static bool IsBridge(string name) =>
            (name.Contains("Bridge", StringComparison.Ordinal) || name.Contains("Pier_", StringComparison.Ordinal) || name.Contains("Deck_", StringComparison.Ordinal))
            && !name.Contains("Fence", StringComparison.Ordinal) && !name.Contains("Pillar", StringComparison.Ordinal);

        private static bool Skip(string name) =>
            name.StartsWith("Co_", StringComparison.Ordinal) || name.StartsWith("Fx", StringComparison.Ordinal) || name.StartsWith("BgMD", StringComparison.Ordinal)
            || name.Contains("skydome", StringComparison.OrdinalIgnoreCase)
            || name is "1M_Cube" or "Cube" or "ObjMD_Cube_A"; // plain boxes closing the room above

        private static bool Overlaps(float[] px, float[] py, int w, int h) =>
            px.Max() >= 0 && px.Min() < w && py.Max() >= 0 && py.Min() < h;


        private sealed record Buffers(uint[] Color, float[] Depth, uint[] Floor, float[] FloorDepth, float[] Cap);

        private static void Triangle(float[] px, float[] py, float[] pz, Mesh mesh, int a, int b, int c, Tex? tex, bool cutout, bool fallback, uint mark, uint plain, double shade, Buffers buf, int w, int h, bool noCover = false)
        {
            var depth = buf.Depth;
            var floorDepth = buf.FloorDepth;
            var cap = buf.Cap;
            float x0 = px[a], y0 = py[a], x1 = px[b], y1 = py[b], x2 = px[c], y2 = py[c];
            float d = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2);
            if (!(Math.Abs(d) >= 1e-6) || !float.IsFinite(d) || Math.Abs(x0) + Math.Abs(x1) + Math.Abs(x2) + Math.Abs(y0) + Math.Abs(y1) + Math.Abs(y2) > 1e8) return;
            int minx = Math.Max(0, (int)Math.Floor(Math.Min(x0, Math.Min(x1, x2)))), maxx = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(x0, Math.Max(x1, x2))));
            int miny = Math.Max(0, (int)Math.Floor(Math.Min(y0, Math.Min(y1, y2)))), maxy = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(y0, Math.Max(y1, y2))));
            for (int y = miny; y <= maxy; y++)
            for (int x = minx; x <= maxx; x++)
            {
                float cx = x + 0.5f, cy = y + 0.5f;
                float l0 = ((y1 - y2) * (cx - x2) + (x2 - x1) * (cy - y2)) / d;
                float l1 = ((y2 - y0) * (cx - x2) + (x0 - x2) * (cy - y2)) / d;
                float l2 = 1 - l0 - l1;
                if (l0 < 0 || l1 < 0 || l2 < 0) continue;
                float z = l0 * pz[a] + l1 * pz[b] + l2 * pz[c];
                int k = y * w + x;
                // a collision piece only shows where what is visible is clearly below it (or nothing is); one that is
                // never seen in the game (noCover) doesn't cover the paths either, so they aren't marked hidden under it
                float margin = fallback ? 30 : 0;
                bool top = z > depth[k] + margin && !(noCover && cap[k] != float.MinValue && z > cap[k]);
                bool under = z <= cap[k] && z > floorDepth[k] + margin;
                if (!top && !under) continue;
                uint col = plain;
                float u = tex == null ? 0 : l0 * mesh.U[a] + l1 * mesh.U[b] + l2 * mesh.U[c];
                float v = tex == null ? 0 : l0 * mesh.V[a] + l1 * mesh.V[b] + l2 * mesh.V[c];
                if (tex != null && float.IsFinite(u) && float.IsFinite(v) && Math.Abs(u) < 1e6 && Math.Abs(v) < 1e6)
                {
                    int tu = (int)((u - Math.Floor(u)) * tex.W), tv = (int)((v - Math.Floor(v)) * tex.H);
                    col = tex.Px[Math.Clamp(tv, 0, tex.H - 1) * tex.W + Math.Clamp(tu, 0, tex.W - 1)];
                    if (cutout && tex.Alpha && (col >> 24) < 128) continue; // leaves, grass cut-outs
                }
                uint rr = (uint)Math.Min(255, ((col >> 16) & 255) * shade), gg = (uint)Math.Min(255, ((col >> 8) & 255) * shade), bb = (uint)Math.Min(255, (col & 255) * shade);
                uint shaded = mark | (rr << 16) | (gg << 8) | bb;
                if (top) { depth[k] = z; buf.Color[k] = shaded; }
                if (under) { floorDepth[k] = z; buf.Floor[k] = shaded; }
            }
        }

        // ================= packages =================

        private static string Rel(string gamePath) => "Octopath_Traveler/Content/" + gamePath[6..];

        private static UPackage? Package(GamePak pak, string gamePath)
        {
            var asset = pak.TryRead(Rel(gamePath) + ".uasset");
            var exp = pak.TryRead(Rel(gamePath) + ".uexp");
            return asset == null || exp == null ? null : new UPackage(asset, exp);
        }

        private static string? MeshMaterial(GamePak pak, string meshPath)
        {
            var pkg = Package(pak, meshPath);
            if (pkg == null) return null;
            for (int i = 0; i < pkg.Exports.Count; i++)
            {
                if (pkg.ClassName(i) != "StaticMesh") continue;
                try
                {
                    var p = pkg.ReadExport(i);
                    if (p["StaticMaterials"] is JsonArray slots && slots.Count > 0 && slots[0]?["MaterialInterface"] is JsonValue mv && mv.GetValue<int>() is int r && r < 0)
                        return pkg.ImportPackage(r);
                }
                catch (Exception)
                {
                    // no material
                }
            }
            return null;
        }

        private static readonly string[] ColorParameters = { "BaseTexture", "BaseColor", "Base", "Diffuse", "Albedo", "Color", "Tex" };

        /// <summary>The colour texture of a material: its texture parameters, else its parent's, else the first colour texture it uses.</summary>
        private static string? MaterialTexture(GamePak pak, string material, int depthLevel)
        {
            if (MatCache.TryGetValue(material, out var cached)) return cached;
            MatCache[material] = null;
            string? result = null;
            var pkg = depthLevel < 6 ? Package(pak, material) : null;
            if (pkg != null)
            {
                for (int i = 0; i < pkg.Exports.Count && result == null; i++)
                {
                    if (!pkg.ClassName(i).StartsWith("MaterialInstance", StringComparison.Ordinal)) continue;
                    JsonObject p;
                    try { p = pkg.ReadExport(i); }
                    catch (Exception) { continue; }
                    if (p["TextureParameterValues"] is JsonArray parameters)
                    {
                        var candidates = parameters.OfType<JsonObject>()
                            .Select(o => (Name: o["ParameterName"]?.GetValue<string>() ?? string.Empty, Ref: o["ParameterValue"] is JsonValue v ? v.GetValue<int>() : 0))
                            .Where(t => t.Ref < 0 && !IsDataTexture(t.Name)).ToList();
                        var best = ColorParameters.Select(cp => candidates.FirstOrDefault(t => t.Name.Contains(cp, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(t => t.Ref != 0);
                        if (best.Ref == 0 && candidates.Count > 0) best = candidates[0];
                        if (best.Ref != 0) result = pkg.ImportPackage(best.Ref);
                    }
                    if (result == null && p["Parent"] is JsonValue parent && parent.GetValue<int>() is int pr && pr < 0 && pkg.ImportPackage(pr) is string parentPath)
                        result = MaterialTexture(pak, parentPath, depthLevel + 1);
                }
                if (result == null)
                {
                    for (int i = 0; i < pkg.Imports.Count; i++)
                        if (pkg.Imports[i].Class == "Texture2D" && !IsDataTexture(pkg.Imports[i].Name))
                        {
                            result = pkg.ImportPackage(-(i + 1));
                            break;
                        }
                }
            }
            MatCache[material] = result;
            return result;
        }

        private static bool IsDataTexture(string name) =>
            name.Contains("Normal") || name.Contains("Mask") || name.Contains("Combined") || name.Contains("Rough") || name.Contains("Spec")
            || name.EndsWith("_no", StringComparison.Ordinal) || name.EndsWith("_N", StringComparison.Ordinal);

        private static Mesh? LoadMesh(GamePak pak, string path)
        {
            if (MeshCache.TryGetValue(path, out var mesh)) return mesh;
            var data = pak.TryRead(Rel(path) + ".uexp");
            mesh = data == null ? null : ReadMesh(data);
            MeshCache[path] = mesh;
            return mesh;
        }

        /// <summary>LOD0 of a cooked static mesh: positions, first UV channel, triangles.</summary>
        private static Mesh? ReadMesh(byte[] b)
        {
            int I(int o) => BitConverter.ToInt32(b, o);
            for (int o = 0; o + 16 < b.Length; o++)
            {
                if (I(o) != 12 || I(o + 8) != 12 || I(o + 4) != I(o + 12) || I(o + 4) <= 2 || I(o + 4) > 5_000_000) continue;
                int n = I(o + 4), p = o + 16;
                if (p + n * 12 > b.Length) continue;
                var mesh = new Mesh { X = new float[n], Y = new float[n], Z = new float[n], U = new float[n], V = new float[n] };
                for (int i = 0; i < n; i++)
                {
                    mesh.X[i] = BitConverter.ToSingle(b, p + i * 12);
                    mesh.Y[i] = BitConverter.ToSingle(b, p + i * 12 + 4);
                    mesh.Z[i] = BitConverter.ToSingle(b, p + i * 12 + 8);
                }
                p += n * 12;
                // FStaticMeshVertexBuffer: strip flags (2 bytes), NumTexCoords, Stride, NumVertices, bUseFullPrecisionUVs,
                // bUseHighPrecisionTangentBasis, then the vertices (tangents, UVs)
                int q = p;
                if (p + 30 < b.Length)
                {
                    int stride = I(p + 6), count = I(p + 10), full = I(p + 14), highTangents = I(p + 18);
                    if (count == n && I(p + 22) == stride && I(p + 26) == n && stride > 0 && p + 30 + (long)n * stride <= b.Length)
                    {
                        int start = p + 30, uv = highTangents != 0 ? 16 : 8;
                        for (int i = 0; i < n; i++)
                        {
                            int e = start + i * stride + uv;
                            if (full != 0) { mesh.U[i] = BitConverter.ToSingle(b, e); mesh.V[i] = BitConverter.ToSingle(b, e + 4); }
                            else { mesh.U[i] = (float)BitConverter.ToHalf(b, e); mesh.V[i] = (float)BitConverter.ToHalf(b, e + 2); }
                        }
                        q = start + n * stride;
                    }
                }
                for (int s = q; s + 12 < b.Length; s++)
                {
                    int is32 = I(s), es = I(s + 4), cnt = I(s + 8);
                    if (!((is32 == 0 || is32 == 1) && es == 1 && cnt > 0 && cnt % (is32 == 1 ? 12 : 6) == 0 && s + 12 + cnt <= b.Length)) continue;
                    int st = is32 == 1 ? 4 : 2, k = cnt / st, max = 0;
                    var idx = new int[k];
                    bool ok = true;
                    for (int i = 0; i < k && ok; i++)
                    {
                        int x = st == 4 ? I(s + 12 + i * 4) : BitConverter.ToUInt16(b, s + 12 + i * 2);
                        if (x >= n) ok = false;
                        max = Math.Max(max, x);
                        idx[i] = x;
                    }
                    if (ok && max > n / 2)
                    {
                        mesh.Idx = idx;
                        return mesh;
                    }
                }
                return null;
            }
            return null;
        }

        private static Tex? LoadTex(GamePak pak, string path)
        {
            if (TexCache.TryGetValue(path, out var tex)) return tex;
            tex = null;
            try { tex = ReadTex(pak, Rel(path)); }
            catch (Exception) { /* no texture */ }
            TexCache[path] = tex;
            return tex;
        }

        /// <summary>A cooked Texture2D: the largest mip up to 256 px that is stored (inline or in the .ubulk).</summary>
        private static Tex? ReadTex(GamePak pak, string rel)
        {
            var asset = pak.TryRead(rel + ".uasset");
            var exp = pak.TryRead(rel + ".uexp");
            if (asset == null || exp == null) return null;
            var bulk = pak.TryRead(rel + ".ubulk") ?? Array.Empty<byte>();
            int I(int o) => BitConverter.ToInt32(exp, o);
            for (int o = 12; o + 16 < exp.Length; o++)
            {
                int len = I(o);
                if (len < 5 || len > 32 || o + 4 + len > exp.Length) continue;
                if (exp[o + 4] != 'P' || exp[o + 5] != 'F' || exp[o + 6] != '_' || exp[o + 4 + len - 1] != 0) continue;
                var format = Encoding.ASCII.GetString(exp, o + 4, len - 1);
                int p = o + 4 + len;
                int mips = I(p + 4);
                p += 8;
                Tex? best = null;
                for (int m = 0; m < mips && p + 32 <= exp.Length; m++)
                {
                    p += 4; // bCooked
                    uint flags = (uint)I(p);
                    int count = I(p + 4);
                    long offset = BitConverter.ToInt64(exp, p + 12);
                    p += 20;
                    byte[]? data = null;
                    if ((flags & 0x40) != 0)
                    {
                        data = exp.AsSpan(p, count).ToArray();
                        p += count;
                    }
                    else if ((flags & 0x20) == 0 && count > 0)
                    {
                        long off = offset;
                        if (off + count > bulk.Length) off -= asset.Length + exp.Length;
                        if (off >= 0 && off + count <= bulk.Length) data = bulk.AsSpan((int)off, count).ToArray();
                    }
                    int mx = I(p), my = I(p + 4);
                    p += 8;
                    if (data == null || (best != null && mx > 256)) continue;
                    var pixels = Decode(format, data, mx, my);
                    if (pixels == null) return null;
                    best = new Tex { W = mx, H = my, Px = pixels, Alpha = format is "PF_DXT1" or "PF_DXT5" or "PF_B8G8R8A8" };
                    if (mx <= 256) break;
                }
                return best;
            }
            return null;
        }

        private static uint[]? Decode(string format, byte[] d, int w, int h)
        {
            var o = new uint[w * h];
            switch (format)
            {
                case "PF_B8G8R8A8":
                    Buffer.BlockCopy(d, 0, o, 0, Math.Min(d.Length, o.Length * 4));
                    return o;
                case "PF_G8":
                    for (int i = 0; i < w * h && i < d.Length; i++) o[i] = 0xFF000000 | (uint)(d[i] << 16 | d[i] << 8 | d[i]);
                    return o;
                case "PF_DXT1":
                case "PF_DXT5":
                {
                    bool dxt1 = format == "PF_DXT1";
                    int size = dxt1 ? 8 : 16, b = 0;
                    var block = new uint[16];
                    for (int by = 0; by < (h + 3) / 4; by++)
                    for (int bx = 0; bx < (w + 3) / 4; bx++, b += size)
                    {
                        if (b + size > d.Length) return o;
                        ColorBlock(d, dxt1 ? b : b + 8, block, dxt1);
                        if (!dxt1) AlphaBlock(d, b, block);
                        for (int i = 0; i < 16; i++)
                        {
                            int x = bx * 4 + i % 4, y = by * 4 + i / 4;
                            if (x < w && y < h) o[y * w + x] = block[i];
                        }
                    }
                    return o;
                }
            }
            return null;
        }

        private static void AlphaBlock(byte[] d, int p, uint[] block)
        {
            byte a0 = d[p], a1 = d[p + 1];
            var t = new byte[8];
            t[0] = a0;
            t[1] = a1;
            if (a0 > a1) for (int i = 1; i < 7; i++) t[i + 1] = (byte)(((7 - i) * a0 + i * a1) / 7);
            else { for (int i = 1; i < 5; i++) t[i + 1] = (byte)(((5 - i) * a0 + i * a1) / 5); t[6] = 0; t[7] = 255; }
            ulong bits = 0;
            for (int i = 0; i < 6; i++) bits |= (ulong)d[p + 2 + i] << (8 * i);
            for (int i = 0; i < 16; i++) block[i] = (block[i] & 0x00FFFFFF) | ((uint)t[(bits >> (3 * i)) & 7] << 24);
        }

        private static void ColorBlock(byte[] d, int p, uint[] block, bool dxt1)
        {
            int c0 = BitConverter.ToUInt16(d, p), c1 = BitConverter.ToUInt16(d, p + 2);
            static (int R, int G, int B) E(int c) => (((c >> 11) & 31) * 255 / 31, ((c >> 5) & 63) * 255 / 63, (c & 31) * 255 / 31);
            var e0 = E(c0);
            var e1 = E(c1);
            var cs = new uint[4];
            static uint Pack(int r, int g, int b, int a = 255) => ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
            cs[0] = Pack(e0.R, e0.G, e0.B);
            cs[1] = Pack(e1.R, e1.G, e1.B);
            if (c0 > c1 || !dxt1)
            {
                cs[2] = Pack((2 * e0.R + e1.R) / 3, (2 * e0.G + e1.G) / 3, (2 * e0.B + e1.B) / 3);
                cs[3] = Pack((e0.R + 2 * e1.R) / 3, (e0.G + 2 * e1.G) / 3, (e0.B + 2 * e1.B) / 3);
            }
            else
            {
                cs[2] = Pack((e0.R + e1.R) / 2, (e0.G + e1.G) / 2, (e0.B + e1.B) / 2);
                cs[3] = 0;
            }
            uint bits = BitConverter.ToUInt32(d, p + 4);
            for (int i = 0; i < 16; i++) block[i] = cs[(bits >> (2 * i)) & 3];
        }
    }
}
