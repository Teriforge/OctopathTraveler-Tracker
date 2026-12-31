using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace OctopathTraveler
{
    /// <summary>
    /// Read-only access to the game's own .pak (UE4 pak v4, not encrypted, zlib blocks).
    /// Used to draw the chest plans from the user's installed copy of the game; nothing is shipped with the program.
    /// </summary>
    sealed class GamePak : IDisposable
    {
        private const string PakRelative = @"Octopath_Traveler\Content\Paks\Octopath_Traveler-WindowsNoEditor.pak";

        private readonly FileStream _stream;
        private readonly BinaryReader _reader;
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

        public string Path { get; }
        public IReadOnlyCollection<string> Names => _entries.Keys;

        private GamePak(string path)
        {
            Path = path;
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _reader = new BinaryReader(_stream);
            _stream.Seek(-44, SeekOrigin.End);
            uint magic = _reader.ReadUInt32();
            _reader.ReadInt32(); // version
            long indexOffset = _reader.ReadInt64(), indexSize = _reader.ReadInt64();
            if (magic != 0x5A6F12E1)
                throw new InvalidDataException("Not a UE4 .pak file");
            _stream.Seek(indexOffset, SeekOrigin.Begin);
            var index = new BinaryReader(new MemoryStream(_reader.ReadBytes((int)indexSize)));
            ReadFString(index); // mount point
            int count = index.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var name = ReadFString(index);
                _entries[name] = ReadEntry(index);
            }
        }

        public static GamePak Open(string path) => new(path);

        public bool Exists(string name) => _entries.ContainsKey(name);

        public byte[]? TryRead(string name) => _entries.TryGetValue(name, out var e) ? Read(e) : null;

        public byte[] Read(string name) => TryRead(name) ?? throw new FileNotFoundException(name);

        private byte[] Read(Entry e)
        {
            lock (_stream)
            {
                if (e.Compression == 0)
                {
                    _stream.Seek(e.Offset, SeekOrigin.Begin);
                    ReadEntry(_reader); // each file is preceded by a copy of its entry
                    return _reader.ReadBytes((int)e.Size);
                }
                var ms = new MemoryStream((int)e.USize);
                foreach (var (start, end) in e.Blocks)
                {
                    _stream.Seek(start, SeekOrigin.Begin);
                    var comp = _reader.ReadBytes((int)(end - start));
                    using var z = new ZLibStream(new MemoryStream(comp), CompressionMode.Decompress);
                    z.CopyTo(ms);
                }
                return ms.ToArray();
            }
        }

        public void Dispose() => _stream.Dispose();

        private static string ReadFString(BinaryReader r)
        {
            int len = r.ReadInt32();
            if (len == 0) return string.Empty;
            if (len < 0) return Encoding.Unicode.GetString(r.ReadBytes(-len * 2)).TrimEnd('\0');
            return Encoding.ASCII.GetString(r.ReadBytes(len)).TrimEnd('\0');
        }

        private static Entry ReadEntry(BinaryReader r)
        {
            var e = new Entry { Offset = r.ReadInt64(), Size = r.ReadInt64(), USize = r.ReadInt64(), Compression = r.ReadInt32() };
            r.ReadBytes(20); // sha1
            if (e.Compression != 0)
            {
                int blocks = r.ReadInt32();
                for (int i = 0; i < blocks; i++) e.Blocks.Add((r.ReadInt64(), r.ReadInt64()));
            }
            r.ReadByte(); // encrypted
            r.ReadInt32(); // block size
            return e;
        }

        private sealed class Entry
        {
            public long Offset, Size, USize;
            public int Compression;
            public readonly List<(long Start, long End)> Blocks = new();
        }

        // ---- locating the game ----

        /// <summary>The game's .pak: from the running game, the remembered path, or the Steam libraries.</summary>
        public static string? Locate(string? remembered)
        {
            foreach (var candidate in Candidates(remembered))
            {
                try
                {
                    if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate)) return candidate;
                }
                catch (Exception)
                {
                    // inaccessible drive: try the next one
                }
            }
            return null;
        }

        /// <summary>Accepts the .pak itself, the game's .exe or its install folder.</summary>
        public static string? FromUserChoice(string path)
        {
            if (path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)) return File.Exists(path) ? path : null;
            var dir = File.Exists(path) ? System.IO.Path.GetDirectoryName(path)! : path;
            for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
            {
                var pak = System.IO.Path.Combine(d.FullName, PakRelative);
                if (File.Exists(pak)) return pak;
            }
            return null;
        }

        private static IEnumerable<string?> Candidates(string? remembered)
        {
            yield return remembered;
            string? running = null;
            try
            {
                var process = Process.GetProcessesByName("Octopath_Traveler-Win64-Shipping").FirstOrDefault();
                running = process?.MainModule?.FileName;
            }
            catch (Exception)
            {
                // no access to the process
            }
            if (running != null) yield return FromUserChoice(running);
            foreach (var library in SteamLibraries())
                yield return System.IO.Path.Combine(library, "steamapps", "common", "OCTOPATH TRAVELER", PakRelative);
        }

        private static IEnumerable<string> SteamLibraries()
        {
            var roots = new List<string>();
            foreach (var (hive, key, value) in new[]
            {
                (Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                (Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            })
            {
                try
                {
                    if (hive.OpenSubKey(key)?.GetValue(value) is string path && path.Length > 0)
                        roots.Add(path.Replace('/', '\\'));
                }
                catch (Exception)
                {
                    // no registry access
                }
            }
            roots.Add(@"C:\Program Files (x86)\Steam");
            var libraries = new List<string>();
            foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                libraries.Add(root);
                try
                {
                    var vdf = System.IO.Path.Combine(root, "steamapps", "libraryfolders.vdf");
                    if (!File.Exists(vdf)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                catch (Exception)
                {
                    // unreadable: keep the others
                }
            }
            return libraries.Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }
}
