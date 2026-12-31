// Read-only reader for the game's UE4 .pak (version 4, unencrypted): list and extract files.
// Usage: PakReader list <pak> [filter]  |  PakReader extract <pak> <filter> <outDir>
using System.IO.Compression;
using System.Text;

if (args[0] == "table")
{
    // PakReader table <extracted .uasset> [out.json]
    var json = DataTable.Read(args[1]).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    if (args.Length > 2) File.WriteAllText(args[2], json); else Console.WriteLine(json);
    return;
}

if (args[0] == "export")
{
    // PakReader export <extracted Content dir> <game_data.json>
    GameDataExport.Run(args[1], args[2]);
    return;
}

var pakPath = args[1];
using var fs = File.OpenRead(pakPath);
using var br = new BinaryReader(fs);
fs.Seek(-44, SeekOrigin.End);
var magic = br.ReadUInt32(); var version = br.ReadInt32(); long indexOffset = br.ReadInt64(); long indexSize = br.ReadInt64();
if (magic != 0x5A6F12E1) { Console.WriteLine($"bad magic {magic:X}"); return; }
fs.Seek(indexOffset, SeekOrigin.Begin);
var index = new BinaryReader(new MemoryStream(br.ReadBytes((int)indexSize)));
string mount = ReadFString(index);
int count = index.ReadInt32();
var entries = new List<Entry>();
for (int i = 0; i < count; i++)
{
    var name = ReadFString(index);
    entries.Add(ReadEntry(index, name));
}
string filter = args.Length > 2 ? args[2] : "";
var matches = entries.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
if (args[0] == "list")
{
    Console.WriteLine($"version {version}, mount {mount}, {count} files, {matches.Count} match");
    foreach (var e in matches.Take(400)) Console.WriteLine($"{e.Size,10} {e.Name}");
}
else if (args[0] == "extract")
{
    var outDir = args[3];
    foreach (var e in matches)
    {
        var data = ReadData(fs, br, e);
        var path = Path.Combine(outDir, e.Name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }
    Console.WriteLine($"extracted {matches.Count}");
}

static string ReadFString(BinaryReader r)
{
    int len = r.ReadInt32();
    if (len == 0) return "";
    if (len < 0) { var b = r.ReadBytes(-len * 2); return Encoding.Unicode.GetString(b).TrimEnd('\0'); }
    return Encoding.ASCII.GetString(r.ReadBytes(len)).TrimEnd('\0');
}

static Entry ReadEntry(BinaryReader r, string name)
{
    var e = new Entry { Name = name, Offset = r.ReadInt64(), Size = r.ReadInt64(), USize = r.ReadInt64(), Compression = r.ReadInt32() };
    r.ReadBytes(20); // sha1
    if (e.Compression != 0)
    {
        int blocks = r.ReadInt32();
        for (int i = 0; i < blocks; i++) e.Blocks.Add((r.ReadInt64(), r.ReadInt64()));
    }
    e.Encrypted = r.ReadByte() != 0;
    e.BlockSize = r.ReadInt32();
    return e;
}

static byte[] ReadData(FileStream fs, BinaryReader br, Entry e)
{
    // the data is preceded by a copy of the entry header
    fs.Seek(e.Offset, SeekOrigin.Begin);
    var hdr = ReadEntry(br, e.Name);
    long dataStart = fs.Position;
    if (e.Compression == 0)
        return br.ReadBytes((int)e.Size);
    var ms = new MemoryStream();
    foreach (var (start, end) in e.Blocks)
    {
        // block offsets are absolute in pak v4 (relative to file start)
        fs.Seek(start, SeekOrigin.Begin);
        var comp = br.ReadBytes((int)(end - start));
        using var z = new ZLibStream(new MemoryStream(comp), CompressionMode.Decompress);
        z.CopyTo(ms);
    }
    _ = hdr; _ = dataStart;
    return ms.ToArray();
}

class Entry
{
    public string Name = "";
    public long Offset, Size, USize;
    public int Compression, BlockSize;
    public bool Encrypted;
    public List<(long, long)> Blocks = new();
}
