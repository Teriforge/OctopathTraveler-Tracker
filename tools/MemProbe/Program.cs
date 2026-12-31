// Read-only memory probe for Octopath Traveler: looks for save-game structures in the running game.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

var proc = Process.GetProcessesByName("Octopath_Traveler-Win64-Shipping").FirstOrDefault()
    ?? throw new Exception("Game not running");
var mem = new Mem(proc.Id);
Console.WriteLine($"PID {proc.Id}, base 0x{proc.MainModule!.BaseAddress:X}, size 0x{proc.MainModule.ModuleMemorySize:X}");
var regions = mem.Regions().ToList();
Console.WriteLine($"Regions: {regions.Count}, {regions.Sum(r => (long)r.Size) / 1048576} MB");

var saveDir = Directory.GetDirectories(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Octopath_Traveler"))[0];
var saves = Directory.GetFiles(Path.Combine(saveDir, "SaveGames"), "SaveData*.sav").OrderBy(f => f).ToList();

string mode = args.Length > 0 ? args[0] : "find";
if (mode == "find")
{
    foreach (var file in saves)
    {
        var s = File.ReadAllBytes(file);
        var itemFlag = ArrayData(s, "ItemFlag", 4);
        var visited = ArrayData(s, "VisitedMap", 4);
        Console.WriteLine($"== {Path.GetFileName(file)} itemFlag {itemFlag.Length}B visited {visited.Length}B");
        foreach (var (name, pat) in new[] { ("ItemFlag[0..16]", itemFlag[..16]), ("VisitedMap[0..12]", visited[..12]) })
        {
            var hits = mem.Search(regions, pat).Take(10).ToList();
            Console.WriteLine($"   {name}: {string.Join(", ", hits.Select(h => $"0x{h:X}"))}");
        }
    }
}
else if (mode == "dump")
{
    long addr = Convert.ToInt64(args[1], 16);
    int len = args.Length > 2 ? int.Parse(args[2]) : 256;
    var buf = mem.Read(addr, len);
    for (int i = 0; i < buf.Length; i += 16)
        Console.WriteLine($"{addr + i:X12}  {BitConverter.ToString(buf, i, Math.Min(16, buf.Length - i)).Replace('-', ' ')}");
}
else if (mode == "ptr")
{
    // find pointers to an address (8-byte little endian)
    long target = Convert.ToInt64(args[1], 16);
    foreach (var h in mem.Search(regions, BitConverter.GetBytes(target)).Take(20))
        Console.WriteLine($"0x{h:X}: {BitConverter.ToString(mem.Read(h - 8, 32)).Replace('-', ' ')}");
}
else if (mode == "live")
{
    var sig = new byte[] { 0xDC, 0, 0, 0 };
    var sw = Stopwatch.StartNew();
    long found = 0;
    foreach (var h in mem.Search(regions, sig))
    {
        if (h % 8 != 0) continue;
        var b = mem.Read(h - 8, 32);
        long p1 = BitConverter.ToInt64(b, 0), p2 = BitConverter.ToInt64(b, 16);
        int max1 = BitConverter.ToInt32(b, 12), n2 = BitConverter.ToInt32(b, 24), max2 = BitConverter.ToInt32(b, 28);
        if (p1 > 0x10000 && p2 > 0x10000 && max1 >= 220 && n2 == 2500 && max2 >= 2500)
        {
            var v = mem.Read(h - 8 - 0x18, 16);
            if (BitConverter.ToInt32(v, 8) == 10) { found = h - 8; Console.WriteLine($"MapData header 0x{found:X} ({sw.ElapsedMilliseconds} ms)"); }
        }
    }
    if (found == 0) { Console.WriteLine("not found"); return; }
    for (int iter = 0; iter < (args.Length > 1 ? int.Parse(args[1]) : 1); iter++)
    {
        var obj = mem.Read(found - 0x200, 0x300);
        int Off(long a) => (int)(a - (found - 0x200));
        int level = BitConverter.ToInt32(obj, Off(found - 0x1BC));
        int t1 = BitConverter.ToInt32(obj, Off(found - 8));
        int money = BitConverter.ToInt32(obj, Off(found + 0x88));
        long mapPtr = BitConverter.ToInt64(obj, Off(found));
        long enemyPtr = BitConverter.ToInt64(obj, Off(found + 0x10));
        var enemies = mem.Read(enemyPtr, 2500 * 8);
        int analysed = 0, nonzero = 0;
        for (int i = 0; i < 2500; i++) { if (enemies[i * 8] != 0) analysed++; if (BitConverter.ToInt32(enemies, i * 8 + 4) != 0) nonzero++; }
        var maps = mem.Read(mapPtr, 220 * 16);
        int got = 0;
        for (int i = 0; i < 220; i++)
        {
            long dp = BitConverter.ToInt64(maps, i * 16); int n = BitConverter.ToInt32(maps, i * 16 + 8);
            foreach (var x in mem.Read(dp, n)) if (x != 0) got++;
        }
        Console.WriteLine($"{DateTime.Now:T} LevelID={level} time={t1} money={money} enemiesWithWeak={nonzero} analysedFlag={analysed} treasureBytesSet={got}");
        if (iter + 1 < int.Parse(args.Length > 1 ? args[1] : "1")) Thread.Sleep(5000);
    }
}
else if (mode == "hist")
{
    long h = LocateHeader(mem, regions);
    Console.WriteLine($"header 0x{h:X}");
    for (int iter = 0; iter < (args.Length > 1 ? int.Parse(args[1]) : 1); iter++)
    {
        var o = mem.Read(h - 0x1BC, 0x260);
        int level = BitConverter.ToInt32(o, 0);
        long hp = BitConverter.ToInt64(mem.Read(h + 0x60, 8), 0);
        int hn = BitConverter.ToInt32(mem.Read(h + 0x68, 4), 0);
        var hist = mem.Read(hp, Math.Max(0, Math.Min(hn, 64)) * 4);
        Console.WriteLine($"{DateTime.Now:T} savedLevel={level} history(n={hn})=[{string.Join(",", Enumerable.Range(0, hist.Length / 4).Select(k => BitConverter.ToInt32(hist, k * 4)))}]");
        if (args.Length > 1) Thread.Sleep(3000);
    }
}
else if (mode == "levelwatch")
{
    // Differential search of the live "current map" field: seed with the saved LevelID every time the
    // player saves, then keep the addresses whose value moves between valid map IDs while walking.
    int minutes = args.Length > 1 ? int.Parse(args[1]) : 10;
    long h = LocateHeader(mem, regions);
    int saved = -1;
    var cand = new Dictionary<long, (int last, int changes, List<int> hist)>();
    var end = DateTime.Now.AddMinutes(minutes);
    while (DateTime.Now < end)
    {
        int now = BitConverter.ToInt32(mem.Read(h - 0x1BC, 4), 0);
        if (now != saved)
        {
            Console.WriteLine($"{DateTime.Now:T} SAVE detected: level {now} (was {saved})");
            if (saved == -1 || cand.Count == 0 || !cand.Values.Any(c => c.changes > 0))
            {
                // (re)seed
                cand.Clear();
                regions = mem.Regions().ToList();
                foreach (var r in regions)
                {
                    var buf = mem.Read(r.Base, (int)r.Size);
                    for (int i = 0; i + 4 <= buf.Length; i += 4)
                        if (BitConverter.ToInt32(buf, i) == now) cand[r.Base + i] = (now, 0, new List<int> { now });
                }
                Console.WriteLine($"   seeded {cand.Count} candidates");
            }
            else
            {
                // a save while walking: the live field must equal the saved level now
                foreach (var k in cand.Keys.ToList()) if (cand[k].last != now) cand.Remove(k);
                Console.WriteLine($"   kept {cand.Count} candidates equal to saved level");
            }
            saved = now;
        }
        else
        {
            var byRegion = new Dictionary<Mem.Region, List<long>>();
            var sortedKeys = cand.Keys.OrderBy(k => k).ToList();
            int ri = 0;
            foreach (var k in sortedKeys)
            {
                while (ri < regions.Count && regions[ri].Base + regions[ri].Size <= k) ri++;
                if (ri >= regions.Count) break;
                if (k < regions[ri].Base) continue;
                if (!byRegion.TryGetValue(regions[ri], out var l)) byRegion[regions[ri]] = l = new List<long>();
                l.Add(k);
            }
            foreach (var (r, keys) in byRegion)
            {
                var buf = mem.Read(r.Base, (int)r.Size);
                foreach (var k in keys)
                {
                    int v = BitConverter.ToInt32(buf, (int)(k - r.Base));
                    var c = cand[k];
                    if (v < 12 || v > 199) { cand.Remove(k); continue; }
                    if (v != c.last) { c.hist.Add(v); cand[k] = (v, c.changes + 1, c.hist); }
                }
            }
            var moved = cand.Where(c => c.Value.changes > 0).OrderByDescending(c => c.Value.changes).ToList();
            Console.WriteLine($"{DateTime.Now:T} candidates {cand.Count}, changed {moved.Count}" +
                string.Concat(moved.Take(8).Select(m => $"\n   0x{m.Key:X}: {string.Join(">", m.Value.hist)}")));
            if (moved.Count > 0 && moved.Count < 50000)
                foreach (var k in cand.Keys.ToList()) if (cand[k].changes == 0 && moved.Count > 0 && DateTime.Now.Second % 10 == 0) { }
        }
        Thread.Sleep(3000);
    }
    var final = cand.Where(c => c.Value.changes > 0).OrderByDescending(c => c.Value.changes).Take(100);
    Console.WriteLine("FINAL:");
    foreach (var m in final) Console.WriteLine($"   0x{m.Key:X}: {string.Join(">", m.Value.hist)}");
}
else if (mode == "ptrrange")
{
    // pointers (8-aligned, anywhere incl. module image) into [target - span, target]
    long target = Convert.ToInt64(args[1], 16);
    long span = args.Length > 2 ? Convert.ToInt64(args[2], 16) : 0x400;
    var all = mem.Regions(true).ToList();
    var hits = new List<(long at, long to)>();
    foreach (var r in all)
    {
        var buf = mem.Read(r.Base, (int)r.Size);
        for (int i = 0; i + 8 <= buf.Length; i += 8)
        {
            long v = BitConverter.ToInt64(buf, i);
            if (v >= target - span && v <= target) hits.Add((r.Base + i, v));
        }
    }
    foreach (var g in hits.GroupBy(x => x.to).OrderByDescending(g => g.Key).Take(15))
        Console.WriteLine($"-> 0x{g.Key:X} (field at +0x{target - g.Key:X}) from {string.Join(", ", g.Take(6).Select(x => $"0x{x.at:X}"))}{(g.Count() > 6 ? $" (+{g.Count() - 6})" : "")}");
}
else if (mode == "copies")
{
    // every save-like object: header with MapData(220) + EnemyInfo(2500) + VisitedMap(10)
    int loops = args.Length > 1 ? int.Parse(args[1]) : 1;
    var hdrs = new List<long>();
    foreach (var h in mem.Search(regions, new byte[] { 0xDC, 0, 0, 0 }))
    {
        if (h % 8 != 0) continue;
        var b = mem.Read(h - 8, 32);
        if (BitConverter.ToInt64(b, 0) > 0x10000 && BitConverter.ToInt32(b, 24) == 2500 && BitConverter.ToInt32(mem.Read(h - 8 - 0x10, 4), 0) == 10)
            hdrs.Add(h - 8);
    }
    for (int l = 0; l < loops; l++)
    {
        foreach (var hdr in hdrs)
        {
            var o = mem.Read(hdr - 0x1BC, 0x260);
            int level = BitConverter.ToInt32(o, 0), time = BitConverter.ToInt32(mem.Read(hdr - 8, 4), 0), money = BitConverter.ToInt32(mem.Read(hdr + 0x88, 4), 0);
            var e = mem.Read(BitConverter.ToInt64(mem.Read(hdr + 0x10, 8), 0), 2500 * 8);
            int weak = Enumerable.Range(0, 2500).Count(k => BitConverter.ToInt32(e, k * 8 + 4) != 0);
            int sum = Enumerable.Range(0, 2500).Sum(k => EnemyBits(BitConverter.ToInt32(e, k * 8 + 4)));
            Console.WriteLine($"{DateTime.Now:T} hdr 0x{hdr:X} level={level} time={time} money={money} enemiesWithWeak={weak} weakBits={sum}");
            var names = File.Exists(@"C:\octo-dump\out\enemy_weakness.tsv")
                ? File.ReadAllLines(@"C:\octo-dump\out\enemy_weakness.tsv").Skip(1).Select(l => l.Split('\t')).Where(p => p.Length > 1 && uint.TryParse(p[0], out _)).ToDictionary(p => int.Parse(p[0]), p => p[1])
                : new Dictionary<int, string>();
            for (int k = 0; k < 2500; k++)
            {
                int v = BitConverter.ToInt32(e, k * 8 + 4), a = e[k * 8];
                if (v != 0 || a != 0) Console.WriteLine($"     enemy {k} {(names.TryGetValue(k, out var n) ? n : "?")}: analyse={a} weak=0x{v:X}");
            }
        }
        if (l + 1 < loops) Thread.Sleep(4000);
    }
    static int EnemyBits(int v) { int c = 0; for (; v != 0; v &= v - 1) c++; return c; }
}
else if (mode == "allhdr")
{
    // every TArray header with num 220 followed (+0x10) by num 2500, plus any 2500-entry array of weakness ints
    foreach (var h in mem.Search(regions, new byte[] { 0xDC, 0, 0, 0 }))
    {
        if (h % 8 != 0) continue;
        var b = mem.Read(h - 8, 32);
        if (BitConverter.ToInt64(b, 0) > 0x10000 && BitConverter.ToInt32(b, 24) == 2500)
        {
            long hdr = h - 8;
            var o = mem.Read(hdr - 0x1BC, 4);
            long vtGuess = 0;
            Console.WriteLine($"hdr 0x{hdr:X} savedLevel={BitConverter.ToInt32(o, 0)} enemyPtr=0x{BitConverter.ToInt64(b, 16):X} mapPtr=0x{BitConverter.ToInt64(b, 0):X} {vtGuess}");
        }
    }
    // weakness sequence search at any stride (values of the first known enemies)
    long h0 = LocateHeader(mem, regions);
    var e = mem.Read(BitConverter.ToInt64(mem.Read(h0 + 0x10, 8), 0), 2500 * 8);
    var vals = Enumerable.Range(0, 2500).Select(k => BitConverter.ToInt32(e, k * 8 + 4)).ToArray();
    int first = Array.FindIndex(vals, v => v != 0);
    Console.WriteLine($"first nonzero weak idx {first} = 0x{vals[first]:X}, next 0x{vals[first + 1]:X} 0x{vals[first + 2]:X}");
    foreach (var a in mem.Search(regions, BitConverter.GetBytes(vals[first])))
    {
        if (a % 2 != 0) continue;
        for (int stride = 2; stride <= 64; stride += 2)
        {
            var w = mem.Read(a, stride * 6 + 4);
            bool ok = true;
            for (int k = 1; k < 6 && ok; k++) ok = (BitConverter.ToInt32(w, k * stride) & 0xFFFF) == (vals[first + k] & 0xFFFF);
            if (ok) Console.WriteLine($"   weak seq at 0x{a:X} stride {stride}");
        }
    }
}
else if (mode == "live2")
{
    long h0 = LocateHeader(mem, regions);
    var hb = mem.Read(h0, 0x20);
    long mapPtr = BitConverter.ToInt64(hb, 0), enemyPtr = BitConverter.ToInt64(hb, 0x10);
    var e = mem.Read(enemyPtr, 2500 * 8);
    var weapon = Enumerable.Range(0, 2500).Select(k => e[k * 8 + 4]).ToArray();
    var magic = Enumerable.Range(0, 2500).Select(k => e[k * 8 + 5]).ToArray();
    foreach (var (name, arr) in new[] { ("weapon", weapon), ("magic", magic) })
    {
        var pat = arr[1..17];
        var hits = mem.Search(regions, pat).Where(a => a != enemyPtr + 12).Take(10).ToList();
        Console.WriteLine($"{name} bytes contiguous [{BitConverter.ToString(pat)}]: {string.Join(", ", hits.Select(a => $"0x{a:X}"))}");
    }
    // chest arrays: search each distinctive 20-byte map array elsewhere
    var maps = mem.Read(mapPtr, 220 * 16);
    int shown = 0;
    for (int i = 0; i < 220 && shown < 6; i++)
    {
        long dp = BitConverter.ToInt64(maps, i * 16);
        var t = mem.Read(dp, 20);
        int ones = t.Count(x => x != 0);
        if (ones < 3 || ones > 15) continue;
        var hits = mem.Search(regions, t).Where(a => a != dp).Take(8).ToList();
        Console.WriteLine($"map {i} [{BitConverter.ToString(t)}] at 0x{dp:X}: other copies {string.Join(", ", hits.Select(a => $"0x{a:X}"))}");
        shown++;
    }
}
else if (mode == "chestwatch")
{
    int minutes = args.Length > 1 ? int.Parse(args[1]) : 15;
    // counters from the most recent save file
    var latest = saves.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();
    var sv = File.ReadAllBytes(latest);
    int ReadIntKey(string key)
    {
        int i = IndexOf(sv, Encoding.ASCII.GetBytes(key + "\0"), 0);
        return i < 0 ? -1 : BitConverter.ToInt32(sv, i + key.Length + 1 + 4 + 12 + 8 + 1);
    }
    var counters = new Dictionary<string, int> { ["TreasureCount"] = ReadIntKey("TreasureCount"), ["BattleCount"] = ReadIntKey("BattleCount"), ["HiddenPointCount"] = ReadIntKey("HiddenPointCount") };
    Console.WriteLine($"latest save {Path.GetFileName(latest)} {File.GetLastWriteTime(latest):T}: " + string.Join(", ", counters.Select(c => $"{c.Key}={c.Value}")));
    var cand = new Dictionary<long, (string name, int start, int last, Mem.Region reg)>();
    foreach (var r in regions)
    {
        var buf = mem.Read(r.Base, (int)r.Size);
        for (int i = 0; i + 4 <= buf.Length; i += 4)
        {
            int v = BitConverter.ToInt32(buf, i);
            foreach (var c in counters) if (v == c.Value && c.Value > 5) cand[r.Base + i] = (c.Key, v, v, r);
        }
    }
    Console.WriteLine($"counter candidates: {cand.Count}");
    long h = LocateHeader(mem, regions);
    byte[] Arrays(long hdr)
    {
        var b = mem.Read(hdr, 0x20);
        var maps = mem.Read(BitConverter.ToInt64(b, 0), 220 * 16);
        var ms = new MemoryStream();
        for (int i = 0; i < 220; i++) ms.Write(mem.Read(BitConverter.ToInt64(maps, i * 16), 20));
        ms.Write(mem.Read(BitConverter.ToInt64(b, 0x10), 2500 * 8));
        return ms.ToArray();
    }
    var prev = Arrays(h);
    var end = DateTime.Now.AddMinutes(minutes);
    while (DateTime.Now < end)
    {
        Thread.Sleep(2000);
        var hb = mem.Read(h, 0x20);
        if (BitConverter.ToInt32(hb, 8) != 220 || BitConverter.ToInt32(hb, 0x18) != 2500)
        {
            long nh = LocateHeader(mem, mem.Regions().ToList());
            Console.WriteLine($"{DateTime.Now:T} SAVE OBJECT REPLACED 0x{h:X} -> 0x{nh:X} (a save happened)");
            h = nh; if (h == 0) continue;
            var nowArr = Arrays(h); ReportDiff(prev, nowArr, "after save"); prev = nowArr; continue;
        }
        var cur = Arrays(h);
        if (!cur.SequenceEqual(prev)) { ReportDiff(prev, cur, "LIVE (no save)"); prev = cur; }
        // counters: group reads by region
        foreach (var grp in cand.Keys.ToList().GroupBy(k => cand[k].reg))
        {
            if (grp.Key == null) continue;
            var buf = mem.Read(grp.Key.Base, (int)grp.Key.Size);
            foreach (var k in grp)
            {
                var c = cand[k];
                int v = BitConverter.ToInt32(buf, (int)(k - grp.Key.Base));
                if (v < c.start || v > c.start + 20) { cand.Remove(k); continue; }
                if (v != c.last) { Console.WriteLine($"{DateTime.Now:T} counter {c.name} at 0x{k:X}: {c.last} -> {v}"); cand[k] = (c.name, c.start, v, c.reg); }
            }
        }
    }

    static void ReportDiff(byte[] a, byte[] b, string when)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] == b[i]) continue;
            if (i < 220 * 20) Console.WriteLine($"{DateTime.Now:T} [{when}] chest map {i / 20} slot {i % 20}: {a[i]} -> {b[i]}");
            else { int k = (i - 220 * 20) / 8; Console.WriteLine($"{DateTime.Now:T} [{when}] enemy {k} byte {(i - 220 * 20) % 8}: {a[i]:X2} -> {b[i]:X2}"); }
        }
    }
}
else if (mode == "vt")
{
    long rva = Convert.ToInt64(args[1], 16);
    int field = Convert.ToInt32(args[2], 16);
    long vt = (long)proc.MainModule.BaseAddress + rva;
    int loops = args.Length > 3 ? int.Parse(args[3]) : 1;
    var hits = mem.Search(regions, BitConverter.GetBytes(vt)).Where(h => h % 8 == 0).ToList();
    for (int l = 0; l < loops; l++)
    {
        Console.WriteLine($"{DateTime.Now:T} " + string.Join("  ", hits.Select(h => $"0x{h:X}: flags={BitConverter.ToInt32(mem.Read(h + 8, 4), 0):X} v={BitConverter.ToInt32(mem.Read(h + field, 4), 0)}")));
        if (l + 1 < loops) Thread.Sleep(2000);
    }
}
else if (mode == "compare")
{
    long hdr = Convert.ToInt64(args[1], 16);
    var s = File.ReadAllBytes(saves[int.Parse(args[2])]);
    var obj = mem.Read(hdr, 0x20);
    long mapPtr = BitConverter.ToInt64(obj, 0), enemyPtr = BitConverter.ToInt64(obj, 0x10);
    var maps = mem.Read(mapPtr, 220 * 16);
    var key = Encoding.ASCII.GetBytes("TreasureStateArray_");
    int i = 0, idx = 0, diff = 0;
    while ((i = IndexOf(s, key, i)) >= 0)
    {
        int nameLen = BitConverter.ToInt32(s, i - 4);
        var file = s[(i + nameLen + 4 + 14 + 8 + 4 + 13 + 1 + 4)..][..20];
        var m = mem.Read(BitConverter.ToInt64(maps, idx * 16), 20);
        if (!file.SequenceEqual(m)) { diff++; if (diff < 5) Console.WriteLine($"map {idx} file {BitConverter.ToString(file)} mem {BitConverter.ToString(m)}"); }
        idx++; i += nameLen;
    }
    Console.WriteLine($"maps compared {idx}, different {diff}");
    var weak = WeaknessList(s);
    var e = mem.Read(enemyPtr, 2500 * 8);
    int ed = Enumerable.Range(0, 2500).Count(k => BitConverter.ToInt32(e, k * 8 + 4) != weak[k]);
    Console.WriteLine($"enemies compared {weak.Count}, different {ed}");
}
else if (mode == "weak")
{
    // EnemyInfoData guess: struct {bool IsAnalyse; int WeaknessOpen} stride 8, 2500 entries
    var s = File.ReadAllBytes(saves[int.Parse(args[1])]);
    var weak = WeaknessList(s);
    Console.WriteLine($"weak entries {weak.Count}, nonzero {weak.Count(w => w != 0)}");
    // pattern: first 40 entries' int values at stride 8 (+4)
    int n = 40;
    foreach (var r in regions)
    {
        var buf = mem.Read(r.Base, (int)r.Size);
        for (int i = 0; i + n * 8 + 8 <= buf.Length; i += 4)
        {
            int ok = 0;
            for (int k = 0; k < n; k++) { if (BitConverter.ToInt32(buf, i + k * 8 + 4) == weak[k]) ok++; else break; }
            if (ok == n) Console.WriteLine($"stride8 hit 0x{r.Base + i:X}");
        }
    }
}

static long LocateHeader(Mem mem, List<Mem.Region> regions)
{
    foreach (var h in mem.Search(regions, new byte[] { 0xDC, 0, 0, 0 }))
    {
        if (h % 8 != 0) continue;
        var b = mem.Read(h - 8, 32);
        if (BitConverter.ToInt64(b, 0) > 0x10000 && BitConverter.ToInt32(b, 24) == 2500 && BitConverter.ToInt32(mem.Read(h - 8 - 0x10, 4), 0) == 10)
            return h - 8;
    }
    return 0;
}

static byte[] ArrayData(byte[] s, string key, int elem)
{
    int i = IndexOf(s, Encoding.ASCII.GetBytes(key + "\0"), 0);
    // key, len, "ArrayProperty\0", int64 size, len, "IntProperty\0", 0 pad, int count, data
    int p = i + key.Length + 1 + 4 + 14 + 8;
    int tlen = BitConverter.ToInt32(s, p); p += 4 + tlen + 1;
    int count = BitConverter.ToInt32(s, p); p += 4;
    return s[p..(p + count * elem)];
}

static List<int> WeaknessList(byte[] s)
{
    var list = new List<int>();
    var key = Encoding.ASCII.GetBytes("WeaknessOpen_");
    int i = 0;
    while ((i = IndexOf(s, key, i)) >= 0)
    {
        // name (len prefixed), "IntProperty\0", int64 size, pad byte, value
        int nameLen = BitConverter.ToInt32(s, i - 4);
        int p = i + nameLen + 4 + 12 + 8 + 1;
        list.Add(BitConverter.ToInt32(s, p));
        i += nameLen;
    }
    return list;
}

static int IndexOf(byte[] h, byte[] n, int start)
{
    for (int i = start; i <= h.Length - n.Length; i++)
    {
        int j = 0;
        while (j < n.Length && h[i + j] == n[j]) j++;
        if (j == n.Length) return i;
    }
    return -1;
}

class Mem
{
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr h, long addr, byte[] buf, int size, out IntPtr read);
    [DllImport("kernel32.dll")] static extern int VirtualQueryEx(IntPtr h, long addr, out MBI info, int len);
    [StructLayout(LayoutKind.Sequential)]
    struct MBI { public long BaseAddress, AllocationBase; public int AllocationProtect, pad0; public long RegionSize; public int State, Protect, Type, pad1; }

    readonly IntPtr _h;
    public Mem(int pid) { _h = OpenProcess(0x0410, false, pid); if (_h == IntPtr.Zero) throw new Exception("OpenProcess failed"); }

    public record Region(long Base, long Size);

    public IEnumerable<Region> Regions(bool includeImage = false)
    {
        long a = 0;
        while (VirtualQueryEx(_h, a, out var m, Marshal.SizeOf<MBI>()) != 0)
        {
            // committed, private (heap) [or image], readable/writable (incl. write-copy), not guard
            bool type = m.Type == 0x20000 || (includeImage && m.Type == 0x1000000);
            if (m.State == 0x1000 && type && (m.Protect & 0x0C) != 0 && (m.Protect & 0x100) == 0 && m.RegionSize < 512L * 1048576)
                yield return new Region(m.BaseAddress, m.RegionSize);
            a = m.BaseAddress + m.RegionSize;
            if (a <= 0) break;
        }
    }

    public byte[] Read(long addr, int len)
    {
        var buf = new byte[len];
        ReadProcessMemory(_h, addr, buf, len, out var read);
        return buf;
    }

    static List<int> FindAll(byte[] buf, byte[] pat)
    {
        var list = new List<int>();
        int off = 0;
        while (off < buf.Length)
        {
            int i = buf.AsSpan(off).IndexOf(pat);
            if (i < 0) break;
            list.Add(off + i);
            off += i + 1;
        }
        return list;
    }

    public IEnumerable<long> Search(List<Region> regions, byte[] pat)
    {
        foreach (var r in regions)
        {
            var buf = Read(r.Base, (int)r.Size);
            foreach (var i in FindAll(buf, pat))
                yield return r.Base + i;
        }
    }
}
