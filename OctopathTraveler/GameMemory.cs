using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace OctopathTraveler
{
    /// <summary>
    /// Read-only access to the running game (Steam, Octopath_Traveler-Win64-Shipping).
    /// The game keeps its save data in one object whose arrays match the save file 1:1
    /// (MapData = 220 treasure arrays, EnemyInfoData = 2500 weakness entries, ...).
    /// The object is found by a signature: the MapData TArray header (num 220) followed by
    /// the EnemyInfoData TArray header (num 2500), with VisitedMap (num 10) right before.
    /// </summary>
    sealed class GameMemory : IDisposable
    {
        private const int MapCount = 220;
        private const int EnemyCount = 2500;
        private const int VisitedCount = 10;

        // Offsets relative to the MapData TArray header.
        private const long OffEnemyInfo = 0x10;
        private const long OffVisitedMap = -0x18;
        private const long OffItemFlag = -0x180;
        private const long OffLevelId = -0x1BC;
        private const long OffMoney = 0x88;
        // NPCEventList: TArray of NPCEventData (0x38 bytes: IsSwoon, DownedFlag[], IsPurchasedItem[], SwoonBattleID,
        // PurchaseRestock, HearFlag), in the order of the save's list (the NPC's unique index)
        private const long OffNpcEvents = -0x70;
        private const int NpcEventSize = 0x38;

        // The save data object is only written when the game saves (and the autosave done on a map
        // change still holds the previous map), so the live map comes from another object: the
        // instance (not the class default object) whose vtable is at this RVA keeps the current
        // map ID at +0x36C. Found by differential search on the Steam build.
        private const long LiveMapVTableRva = 0x1BB5238;
        private const long OffLiveMapId = 0x36C;
        private const int ClassDefaultObjectFlags = 0x10 | 0x20; // RF_ClassDefaultObject | RF_ArchetypeObject

        private IntPtr _handle;
        private int _pid;
        private long _header;
        private long _moduleBase;
        private long _liveObject;
        private int _lastLiveMapId;

        public bool IsAttached => _handle != IntPtr.Zero && _header != 0;

        public static Process? FindGame()
        {
            return Process.GetProcessesByName("Octopath_Traveler-Win64-Shipping").FirstOrDefault();
        }

        /// <summary>Reads the current game state, attaching / locating the data object when needed. Returns null if not available.</summary>
        public GameSnapshot? Read()
        {
            var process = FindGame();
            if (process == null)
            {
                Detach();
                return null;
            }
            if (process.Id != _pid)
            {
                Detach();
                _handle = OpenProcess(ProcessQueryInformation | ProcessVmRead, false, process.Id);
                if (_handle == IntPtr.Zero) return null;
                _pid = process.Id;
                try { _moduleBase = process.MainModule?.BaseAddress.ToInt64() ?? 0; } catch (Exception) { _moduleBase = 0; }
            }

            GameSnapshot? snapshot = null;
            if (_header != 0)
            {
                snapshot = ReadSnapshot(_header);
                if (snapshot == null)
                    _header = 0; // a new save object is created on every save
            }
            if (_header == 0)
            {
                _header = Locate();
                snapshot = _header == 0 ? null : ReadSnapshot(_header);
            }
            if (snapshot == null)
                return null;

            int liveMap = ReadLiveMapId();
            if (liveMap > 0)
                snapshot.LevelId = liveMap;

            // the pawn is replaced on every map change: find the chain again when it stops giving a position
            // (or when it no longer leads to the party, e.g. it was found while a map was loading)
            if (_playerChain != null && (ReadPlayerLocation() == null || !ChainStillOnPawn()))
            {
                _playerChain = null;
                _nextPlayerDiscovery = default;
            }
            try
            {
                DiscoverPlayerChain();
            }
            catch (Exception)
            {
                // the compass is optional
            }
            return snapshot;
        }

        /// <summary>
        /// The party's position on the live map, for the chest map compass. Cheap (a few reads of a cached address),
        /// so it can be polled often; the address is located by <see cref="Read"/>. Null when unknown.
        /// </summary>
        public PlayerPosition? ReadPlayer()
        {
            if (_handle == IntPtr.Zero || _lastLiveMapId == 0) return null;
            var location = ReadPlayerLocation();
            if (location is not { } l) return null;

            // The characters are sprites: the actor never rotates, so the heading is the last direction walked.
            if (_headingMap != _lastLiveMapId)
            {
                _headingMap = _lastLiveMapId;
                _headingFrom = (l.X, l.Y);
                _heading = null;
            }
            double dx = l.X - _headingFrom.X, dy = l.Y - _headingFrom.Y;
            if (dx * dx + dy * dy > 40 * 40)
            {
                if (dx * dx + dy * dy < 3000 * 3000) // not a teleport
                    _heading = (float)(Math.Atan2(dy, dx) * 180 / Math.PI);
                _headingFrom = (l.X, l.Y);
            }
            return new PlayerPosition(_lastLiveMapId, l.X, l.Y, l.Z, _heading);
        }

        private int _headingMap;
        private (float X, float Y) _headingFrom;
        private float? _heading;

        // GWorld (UWorld*), found by the usual UE4 code signatures in the Steam exe.
        private const long GWorldRva = 0x2AC90F8;

        /// <summary>
        /// Offsets of GWorld → GameInstance → LocalPlayers (TArray) → [0] → PlayerController → Pawn → RootComponent →
        /// ComponentToWorld (FTransform), discovered once per game run (see <see cref="DiscoverPlayerChain"/>).
        /// </summary>
        private int[]? _playerChain;
        private DateTime _nextPlayerDiscovery;

        private (float X, float Y, float Z, float? Yaw)? ReadPlayerLocation()
        {
            if (_moduleBase == 0 || _playerChain is not { } c) return null;
            long world = ReadInt64(_moduleBase + GWorldRva);
            long gi = ReadInt64(world + c[0]);
            long lp = ReadInt64(ReadInt64(gi + c[1]));
            long pc = ReadInt64(lp + c[2]);
            long pawn = ReadInt64(pc + c[3]);
            long comp = ReadInt64(pawn + c[4]);
            var b = ReadBytes(comp + c[5], 48);
            return b != null ? ParseTransform(b, 0) : null;
        }

        /// <summary>A FTransform (rotation quaternion, translation, scale): position and yaw, or null when it doesn't look like one.</summary>
        private static (float X, float Y, float Z, float? Yaw)? ParseTransform(byte[] b, int t)
        {
            float qx = BitConverter.ToSingle(b, t), qy = BitConverter.ToSingle(b, t + 4), qz = BitConverter.ToSingle(b, t + 8), qw = BitConverter.ToSingle(b, t + 12);
            float x = BitConverter.ToSingle(b, t + 16), y = BitConverter.ToSingle(b, t + 20), z = BitConverter.ToSingle(b, t + 24);
            float sx = BitConverter.ToSingle(b, t + 32), sy = BitConverter.ToSingle(b, t + 36), sz = BitConverter.ToSingle(b, t + 40);
            float norm = qx * qx + qy * qy + qz * qz + qw * qw;
            if (!(Math.Abs(norm - 1) < 0.01f) || !(Math.Abs(sx - 1) < 0.5f && Math.Abs(sy - 1) < 0.5f && Math.Abs(sz - 1) < 0.5f))
                return null;
            if (!(Math.Abs(x) < 1e6f && Math.Abs(y) < 1e6f && Math.Abs(z) < 1e6f) || (x == 0 && y == 0))
                return null;
            double yaw = Math.Atan2(2 * (qw * qz + qx * qy), 1 - 2 * (qy * qy + qz * qz)) * 180 / Math.PI;
            return (x, y, z, (float)yaw);
        }

        /// <summary>
        /// Finds the offsets of the player chain by structure instead of hard-coding them: the GameInstance is the
        /// object of the world holding a one-element LocalPlayers array, the pawn is the first object of the
        /// PlayerController that points back to it, and its root component is the first one with a valid transform.
        /// </summary>
        private void DiscoverPlayerChain()
        {
            if (_moduleBase == 0 || _playerChain != null || DateTime.UtcNow < _nextPlayerDiscovery) return;
            _nextPlayerDiscovery = DateTime.UtcNow.AddSeconds(3);
            long world = ReadInt64(_moduleBase + GWorldRva);
            if (!IsGameObject(world)) return;
            var worldBytes = ReadBytes(world, 0x400);
            if (worldBytes == null) return;
            for (int o0 = 0x30; o0 < worldBytes.Length; o0 += 8)
            {
                long gi = BitConverter.ToInt64(worldBytes, o0);
                if (!IsGameObject(gi)) continue;
                var giBytes = ReadBytes(gi, 0x80);
                if (giBytes == null) continue;
                for (int o1 = 0x28; o1 + 16 <= giBytes.Length; o1 += 8)
                {
                    long data = BitConverter.ToInt64(giBytes, o1);
                    int num = BitConverter.ToInt32(giBytes, o1 + 8), max = BitConverter.ToInt32(giBytes, o1 + 12);
                    if (num != 1 || max < 1 || max > 8 || data < 0x10000) continue;
                    long lp = ReadInt64(data);
                    if (!IsGameObject(lp)) continue;
                    for (int o2 = 0x28; o2 < 0x60; o2 += 8)
                    {
                        long pc = ReadInt64(lp + o2);
                        if (!IsGameObject(pc)) continue;
                        var pcBytes = ReadBytes(pc, 0x600);
                        if (pcBytes == null) continue;
                        for (int o3 = 0x200; o3 < pcBytes.Length; o3 += 8)
                        {
                            long pawn = BitConverter.ToInt64(pcBytes, o3);
                            // the controller points to its pawn several times (Pawn, AcknowledgedPawn, Character); the
                            // camera manager, HUD... only once. While a map loads there is no pawn yet: wait for it
                            // instead of following the camera, which is far from the party.
                            if (pawn == pc || CountPointer(pcBytes, pawn) < 2 || !IsGameObject(pawn)) continue;
                            var pawnBytes = ReadBytes(pawn, 0x600);
                            if (pawnBytes == null || !ContainsPointer(pawnBytes, pc)) continue;
                            for (int o4 = 0x100; o4 < 0x300; o4 += 8)
                            {
                                long comp = BitConverter.ToInt64(pawnBytes, o4);
                                if (comp == pawn || !IsGameObject(comp)) continue;
                                var compBytes = ReadBytes(comp, 0x400);
                                if (compBytes == null) continue;
                                for (int o5 = 0x80; o5 + 48 <= compBytes.Length; o5 += 16)
                                {
                                    if (ParseTransform(compBytes, o5) == null) continue;
                                    _playerChain = new[] { o0, o1, o2, o3, o4, o5 };
                                    return;
                                }
                            }
                        }
                    }
                }
            }
        }

        private static int CountPointer(byte[] bytes, long value)
        {
            int count = 0;
            for (int i = 0; i + 8 <= bytes.Length; i += 8)
                if (BitConverter.ToInt64(bytes, i) == value) count++;
            return count;
        }

        /// <summary>The chain still leads to the controller's pawn (not a stale or other object).</summary>
        private bool ChainStillOnPawn()
        {
            if (_moduleBase == 0 || _playerChain is not { } c) return false;
            long world = ReadInt64(_moduleBase + GWorldRva);
            long gi = ReadInt64(world + c[0]);
            long lp = ReadInt64(ReadInt64(gi + c[1]));
            long pc = ReadInt64(lp + c[2]);
            var pcBytes = ReadBytes(pc, 0x600);
            if (pcBytes == null || c[3] + 8 > pcBytes.Length) return false;
            long pawn = BitConverter.ToInt64(pcBytes, c[3]);
            return pawn != 0 && CountPointer(pcBytes, pawn) >= 2;
        }

        private static bool ContainsPointer(byte[] bytes, long value)
        {
            for (int i = 0; i + 8 <= bytes.Length; i += 8)
                if (BitConverter.ToInt64(bytes, i) == value) return true;
            return false;
        }

        /// <summary>A UObject of the game: aligned heap pointer whose vtable is in the game's module.</summary>
        private bool IsGameObject(long address)
        {
            if (address < 0x10000 || address > 0x7FFFFFFFFFFF || (address & 7) != 0) return false;
            long vtable = ReadInt64(address);
            return vtable >= _moduleBase && vtable < _moduleBase + 0x4000000;
        }

        private int ReadLiveMapId()
        {
            if (_moduleBase == 0) return 0;
            long vtable = _moduleBase + LiveMapVTableRva;
            if (_liveObject == 0 || ReadInt64(_liveObject) != vtable)
                _liveObject = LocateLiveObject(vtable);
            if (_liveObject == 0) return 0;

            int id = ReadInt32(_liveObject + OffLiveMapId);
            // 0 / out of range while a map is loading: keep the last known map
            if (id >= 12 && id < 1000)
                _lastLiveMapId = id;
            return _lastLiveMapId;
        }

        private long LocateLiveObject(long vtable)
        {
            foreach (var address in FindAll(BitConverter.GetBytes(vtable), 8))
            {
                int flags = ReadInt32(address + 8);
                if ((flags & ClassDefaultObjectFlags) == 0)
                    return address;
            }
            return 0;
        }

        private long ReadInt64(long address) => ReadBytes(address, 8) is { } b ? BitConverter.ToInt64(b, 0) : 0;

        private int ReadInt32(long address) => ReadBytes(address, 4) is { } b ? BitConverter.ToInt32(b, 0) : 0;

        private GameSnapshot? ReadSnapshot(long header)
        {
            var obj = ReadBytes(header + OffLevelId, (int)(OffMoney - OffLevelId + 4));
            if (obj == null) return null;
            long Rel(long offset) => offset - OffLevelId;
            int I32(long offset) => BitConverter.ToInt32(obj, (int)Rel(offset));
            long Ptr(long offset) => BitConverter.ToInt64(obj, (int)Rel(offset));

            if (I32(8) != MapCount || I32(OffEnemyInfo + 8) != EnemyCount || I32(OffVisitedMap + 8) != VisitedCount)
                return null;
            int itemFlagCount = I32(OffItemFlag + 8);
            int levelId = I32(OffLevelId);
            if (itemFlagCount <= 0 || itemFlagCount > 1024 || levelId < 0 || levelId > 1000)
                return null;

            var visited = ReadBytes(Ptr(OffVisitedMap), VisitedCount * 4);
            var itemFlag = ReadBytes(Ptr(OffItemFlag), itemFlagCount * 4);
            var enemies = ReadBytes(Ptr(OffEnemyInfo), EnemyCount * 8);
            var mapHeaders = ReadBytes(Ptr(0), MapCount * 16);
            if (visited == null || itemFlag == null || enemies == null || mapHeaders == null)
                return null;

            var treasures = new byte[MapCount][];
            for (int i = 0; i < MapCount; i++)
            {
                int n = BitConverter.ToInt32(mapHeaders, i * 16 + 8);
                if (n < 0 || n > 256) return null;
                treasures[i] = n == 0 ? Array.Empty<byte>() : ReadBytes(BitConverter.ToInt64(mapHeaders, i * 16), n) ?? Array.Empty<byte>();
            }

            var weakness = new int[EnemyCount];
            for (int i = 0; i < EnemyCount; i++)
                weakness[i] = BitConverter.ToInt32(enemies, i * 8 + 4);

            return new GameSnapshot(levelId, I32(OffMoney), visited, itemFlag, treasures, weakness)
            {
                Missions = ReadMissions(header),
                Npcs = ReadNpcEvents(Ptr(OffNpcEvents), I32(OffNpcEvents + 8)),
            };
        }

        /// <summary>The path action state of every NPC (see <see cref="OffNpcEvents"/>); null when it doesn't look right.</summary>
        private LiveNpcState[]? ReadNpcEvents(long address, int count)
        {
            if (count < 100 || count > 10000) return null;
            var all = ReadBytes(address, count * NpcEventSize);
            if (all == null) return null;
            var result = new LiveNpcState[count];
            for (int k = 0; k < count; k++)
            {
                int b = k * NpcEventSize;
                bool[]? Bools(int offset)
                {
                    long ptr = BitConverter.ToInt64(all, b + offset);
                    int num = BitConverter.ToInt32(all, b + offset + 8), max = BitConverter.ToInt32(all, b + offset + 12);
                    if (num < 0 || num > 64 || max < num) return null;
                    if (num == 0) return Array.Empty<bool>();
                    return ReadBytes(ptr, num) is { } bytes ? Array.ConvertAll(bytes, x => x != 0) : null;
                }
                var downed = Bools(0x08);
                var purchased = Bools(0x18);
                if (downed == null || purchased == null || all[b] > 1 || all[b + 0x30] > 1) return null;
                result[k] = new LiveNpcState(all[b] != 0, downed, purchased, all[b + 0x30] != 0);
            }
            return result;
        }

        private const int RegionCount = 8;
        private const int MissionSlots = 100;

        /// <summary>
        /// SubMissionData: TArray of 8 regions, each holding TArray&lt;int&gt;(100) MissionState and ClearIndex
        /// (same order as in the save). Located structurally near the MapData header; null if not found.
        /// </summary>
        private (int[][] State, int[][] Clear)? ReadMissions(long header)
        {
            const int window = 0x400;
            var around = ReadBytes(header - window, window * 2);
            if (around == null) return null;
            for (int off = 0; off + 16 <= around.Length; off += 8)
            {
                long ptr = BitConverter.ToInt64(around, off);
                int num = BitConverter.ToInt32(around, off + 8), max = BitConverter.ToInt32(around, off + 12);
                if (num != RegionCount || max < RegionCount || ptr <= 0x10000) continue;
                var elements = ReadBytes(ptr, RegionCount * 0x80);
                if (elements == null) continue;

                // offsets of the TArray<int>(100) headers inside the region structs
                var arrays = new List<int>();
                for (int e = 0; e + 16 <= elements.Length; e += 8)
                {
                    if (BitConverter.ToInt32(elements, e + 8) == MissionSlots && BitConverter.ToInt32(elements, e + 12) >= MissionSlots
                        && BitConverter.ToInt64(elements, e) > 0x10000)
                        arrays.Add(e);
                }
                if (arrays.Count < RegionCount * 2 || arrays.Count % RegionCount != 0) continue;
                int perRegion = arrays.Count / RegionCount;
                var state = new int[RegionCount][];
                var clear = new int[RegionCount][];
                bool valid = true;
                for (int r = 0; r < RegionCount && valid; r++)
                {
                    state[r] = ReadInts(BitConverter.ToInt64(elements, arrays[r * perRegion]), MissionSlots);
                    clear[r] = ReadInts(BitConverter.ToInt64(elements, arrays[r * perRegion + 1]), MissionSlots);
                    valid = state[r].All(v => v >= 0 && v <= 2) && clear[r].All(v => v >= 0 && v <= 3);
                }
                if (valid) return (state, clear);
            }
            return null;
        }

        private int[] ReadInts(long address, int count)
        {
            var b = ReadBytes(address, count * 4);
            if (b == null) return Enumerable.Repeat(-1, count).ToArray();
            var result = new int[count];
            for (int i = 0; i < count; i++) result[i] = BitConverter.ToInt32(b, i * 4);
            return result;
        }

        private long Locate()
        {
            // num field of the MapData header: pointer before it, EnemyInfo header 16 bytes later
            foreach (var numAddress in FindAll(BitConverter.GetBytes(MapCount), 8))
            {
                long header = numAddress - 8;
                if (ReadSnapshot(header) != null)
                    return header;
            }
            return 0;
        }

        /// <summary>Addresses (aligned) of a byte pattern in the game's private read/write memory.</summary>
        private IEnumerable<long> FindAll(byte[] pattern, int alignment)
        {
            const int chunkSize = 64 * 1024 * 1024;
            foreach (var (regionBase, regionSize) in Regions().ToList())
            {
                for (long offset = 0; offset < regionSize; offset += chunkSize)
                {
                    int len = (int)Math.Min(chunkSize + 32, regionSize - offset);
                    var buffer = ReadBytes(regionBase + offset, len);
                    if (buffer == null) continue;
                    int start = 0;
                    while (start < buffer.Length)
                    {
                        int i = buffer.AsSpan(start).IndexOf(pattern);
                        if (i < 0) break;
                        start = start + i + 1;
                        long address = regionBase + offset + start - 1;
                        if (address % alignment == 0)
                            yield return address;
                    }
                }
            }
        }

        private IEnumerable<(long, long)> Regions()
        {
            long address = 0;
            while (VirtualQueryEx(_handle, address, out var info, Marshal.SizeOf<MemoryBasicInformation>()) != 0)
            {
                bool readWrite = (info.Protect & PageReadWrite) != 0 && (info.Protect & PageGuard) == 0;
                if (info.State == MemCommit && info.Type == MemPrivate && readWrite)
                    yield return (info.BaseAddress, info.RegionSize);
                address = info.BaseAddress + info.RegionSize;
                if (address <= 0) yield break;
            }
        }

        private byte[]? ReadBytes(long address, int length)
        {
            if (address <= 0 || length <= 0) return null;
            var buffer = new byte[length];
            return ReadProcessMemory(_handle, address, buffer, length, out var read) && read.ToInt64() == length ? buffer : null;
        }

        private void Detach()
        {
            if (_handle != IntPtr.Zero) CloseHandle(_handle);
            _handle = IntPtr.Zero;
            _pid = 0;
            _header = 0;
            _moduleBase = 0;
            _liveObject = 0;
            _lastLiveMapId = 0;
            _playerChain = null;
            _nextPlayerDiscovery = default;
        }

        public void Dispose() => Detach();

        private const int ProcessQueryInformation = 0x0400;
        private const int ProcessVmRead = 0x0010;
        private const int MemCommit = 0x1000;
        private const int MemPrivate = 0x20000;
        private const int PageReadWrite = 0x04;
        private const int PageGuard = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryBasicInformation
        {
            public long BaseAddress;
            public long AllocationBase;
            public int AllocationProtect;
            public int Padding0;
            public long RegionSize;
            public int State;
            public int Protect;
            public int Type;
            public int Padding1;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr process, long address, byte[] buffer, int size, out IntPtr read);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int VirtualQueryEx(IntPtr process, long address, out MemoryBasicInformation info, int length);
    }

    sealed class GameSnapshot
    {
        public GameSnapshot(int levelId, int money, byte[] visitedMap, byte[] itemFlag, byte[][] treasures, int[] weakness)
        {
            LevelId = levelId;
            Money = money;
            VisitedMap = visitedMap;
            ItemFlag = itemFlag;
            Treasures = treasures;
            Weakness = weakness;

            // Cheap change detection between polls
            var hash = new HashCode();
            hash.Add(money);
            hash.AddBytes(visitedMap);
            hash.AddBytes(itemFlag);
            foreach (var t in treasures) hash.AddBytes(t);
            foreach (var w in weakness) hash.Add(w);
            _dataHash = hash.ToHashCode();
        }

        private readonly int _dataHash;

        /// <summary>Current map: the live map when found, else the map stored by the last save.</summary>
        public int LevelId { get; set; }
        public int Money { get; }
        public byte[] VisitedMap { get; }
        public byte[] ItemFlag { get; }
        public byte[][] Treasures { get; }
        public int[] Weakness { get; }
        /// <summary>Side story states per region (MissionState_/ClearIndex_), when found in memory.</summary>
        public (int[][] State, int[][] Clear)? Missions { get; init; }
        /// <summary>Path action state of every NPC (NPCEventList), when found in memory.</summary>
        public LiveNpcState[]? Npcs { get; init; }

        public int Hash
        {
            get
            {
                var hash = new HashCode();
                hash.Add(_dataHash);
                hash.Add(LevelId);
                if (Missions is { } m)
                    foreach (var region in m.State.Concat(m.Clear))
                        foreach (var v in region) hash.Add(v);
                if (Npcs != null)
                    foreach (var n in Npcs)
                    {
                        hash.Add(n.Swoon);
                        hash.Add(n.Heard);
                        foreach (var f in n.Downed) hash.Add(f);
                        foreach (var f in n.Purchased) hash.Add(f);
                    }
                return hash.ToHashCode();
            }
        }

        /// <summary>Copies the live values over the loaded save buffer (same layout as the file, see DataContext).</summary>
        public void ApplyTo(SaveData save)
        {
            save.ApplyGameValues(write =>
            {
                var gvas = new GVAS(null);
                uint? location = Util.FindFirstAddress("PlayerLocation", 0, false);
                gvas.AppendValue(Util.FindFirstAddress("LevelID", location, false));
                if (location != null && gvas.KeyOrNull("LevelID") is { } level)
                    write(level.Address, BitConverter.GetBytes(LevelId));

                gvas = new GVAS(null);
                gvas.AppendValue(Util.FindFirstAddress("Money_", 0, false));
                if (gvas.KeyOrNull("Money") is { } money)
                    write(money.Address, BitConverter.GetBytes(Money));

                gvas = new GVAS(null);
                gvas.AppendValue(Util.FindFirstAddress("VisitedMap", 0, false));
                for (int i = 0; i * 4 < VisitedMap.Length && gvas.KeyOrNull("VisitedMap_" + i) is { } data; i++)
                    write(data.Address, VisitedMap[(i * 4)..(i * 4 + 4)]);

                gvas = new GVAS(null);
                gvas.AppendValue(Util.FindFirstAddress("ItemFlag", Util.FindFirstAddress("Achievement", 0, false), false));
                for (int i = 0; i * 4 < ItemFlag.Length && gvas.KeyOrNull("ItemFlag_" + i) is { } data; i++)
                    write(data.Address, ItemFlag[(i * 4)..(i * 4 + 4)]);

                // TreasureStateArray_xx: name, "ArrayProperty", int64 size, "ByteProperty", pad, int count, bytes
                var treasureKeys = save.FindAddress("TreasureStateArray_", 0);
                for (int i = 0; i < treasureKeys.Count && i < Treasures.Length; i++)
                {
                    uint nameLength = save.ReadNumber(treasureKeys[i] - 4, 4);
                    uint dataAddress = treasureKeys[i] + nameLength + 4 + 14 + 8 + 4 + 13 + 1;
                    uint count = save.ReadNumber(dataAddress, 4);
                    var bytes = Treasures[i];
                    write(dataAddress + 4, bytes.Length > count ? bytes[..(int)count] : bytes);
                }

                // MissionState_ / ClearIndex_ (one ArrayProperty of IntProperty per region):
                // name, "ArrayProperty", int64 size, "IntProperty", pad, int count, ints
                if (Missions is { } missions)
                {
                    void WriteIntArrays(string key, int[][] values)
                    {
                        var keys = save.FindAddress(key, 0);
                        for (int r = 0; r < keys.Count && r < values.Length; r++)
                        {
                            uint nameLength = save.ReadNumber(keys[r] - 4, 4);
                            uint countAddress = keys[r] + nameLength + 4 + 14 + 8 + 4 + 12 + 1;
                            uint count = save.ReadNumber(countAddress, 4);
                            var bytes = values[r].Take((int)Math.Min(count, (uint)values[r].Length)).SelectMany(BitConverter.GetBytes).ToArray();
                            write(countAddress + 4, bytes);
                        }
                    }
                    WriteIntArrays("MissionState_", missions.State);
                    WriteIntArrays("ClearIndex_", missions.Clear);
                }

                // NPCEventList: the same entries, in the same order, as the save's
                if (Npcs is { } npcs)
                {
                    var saved = NpcSaveState.ReadAll();
                    if (saved.Count == npcs.Length)
                        for (int i = 0; i < npcs.Length; i++)
                        {
                            var (live, file) = (npcs[i], saved[i]);
                            if (file.SwoonAddress != 0) write(file.SwoonAddress, new[] { (byte)(live.Swoon ? 1 : 0) });
                            if (file.HeardAddress != 0) write(file.HeardAddress, new[] { (byte)(live.Heard ? 1 : 0) });
                            if (file.DownedAddress != 0 && live.Downed.Length == file.DownedFlags.Length)
                                write(file.DownedAddress, Array.ConvertAll(live.Downed, f => (byte)(f ? 1 : 0)));
                            if (file.PurchasedAddress != 0 && live.Purchased.Length == file.Purchased.Length)
                                write(file.PurchasedAddress, Array.ConvertAll(live.Purchased, f => (byte)(f ? 1 : 0)));
                        }
                }

                // WeaknessOpen_xx: name, "IntProperty", int64 size, pad, int value
                var weaknessKeys = save.FindAddress("WeaknessOpen_", 0);
                for (int i = 0; i < weaknessKeys.Count && i < Weakness.Length; i++)
                {
                    uint nameLength = save.ReadNumber(weaknessKeys[i] - 4, 4);
                    write(weaknessKeys[i] + nameLength + 4 + 12 + 8 + 1, BitConverter.GetBytes(Weakness[i]));
                }
            });
        }
    }

    /// <summary>One NPC's path action state in the running game (an NPCEventData of the live save object).</summary>
    sealed record LiveNpcState(bool Swoon, bool[] Downed, bool[] Purchased, bool Heard);
}
