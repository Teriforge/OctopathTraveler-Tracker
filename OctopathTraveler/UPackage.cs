using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace OctopathTraveler
{
    /// <summary>
    /// Minimal reader for the game's cooked UE 4.18 packages (.uasset/.umap + .uexp): name/import/export tables
    /// and tagged properties. Only what the chest plans need: DataTables, component transforms and box extents.
    /// </summary>
    sealed class UPackage
    {
        public readonly List<string> Names = new();
        public readonly List<(string Class, int Outer, string Name)> Imports = new();
        public readonly List<(int Class, int Outer, string Name, long Size, long Offset)> Exports = new();

        private readonly byte[] _exp;
        private readonly int _headerSize;

        public UPackage(byte[] asset, byte[] exp)
        {
            _exp = exp;
            var r = new BinaryReader(new MemoryStream(asset));
            r.ReadInt32(); // tag
            int legacy = r.ReadInt32();
            if (legacy != -4) r.ReadInt32();
            r.ReadInt32(); r.ReadInt32(); // ue4 / licensee versions
            int customCount = r.ReadInt32();
            r.ReadBytes(customCount * 20);
            _headerSize = r.ReadInt32();
            ReadFString(r); // folder
            r.ReadUInt32(); // flags
            int nameCount = r.ReadInt32(), nameOffset = r.ReadInt32();
            r.ReadInt32(); r.ReadInt32(); // gatherable text
            int exportCount = r.ReadInt32(), exportOffset = r.ReadInt32(), importCount = r.ReadInt32(), importOffset = r.ReadInt32();

            r.BaseStream.Position = nameOffset;
            for (int i = 0; i < nameCount; i++)
            {
                Names.Add(ReadFString(r));
                r.ReadUInt32(); // hashes
            }
            r.BaseStream.Position = importOffset;
            for (int i = 0; i < importCount; i++)
            {
                Name(r); // class package
                var cls = Name(r);
                int outer = r.ReadInt32();
                Imports.Add((cls, outer, Name(r)));
            }
            r.BaseStream.Position = exportOffset;
            for (int i = 0; i < exportCount; i++)
            {
                int cls = r.ReadInt32();
                r.ReadInt32(); r.ReadInt32(); // super, template
                int outer = r.ReadInt32();
                var name = Name(r);
                r.ReadUInt32(); // flags
                long size = r.ReadInt64(), offset = r.ReadInt64();
                r.ReadBytes(12 + 16 + 4 + 4 + 4 + 20);
                Exports.Add((cls, outer, name, size, offset));
            }
        }

        /// <summary>Name of an object reference (negative = import, positive = export).</summary>
        public string RefName(int index) => index < 0 && -index - 1 < Imports.Count ? Imports[-index - 1].Name
            : index > 0 && index - 1 < Exports.Count ? Exports[index - 1].Name : string.Empty;

        public string ClassName(int exportIndex) => RefName(Exports[exportIndex].Class);

        /// <summary>The package path of an import ("/Game/Map/.../KSMapEditorBP_Ground_0_0").</summary>
        public string? ImportPackage(int index)
        {
            if (index >= 0) return null;
            var imp = Imports[-index - 1];
            while (imp.Outer < 0)
                imp = Imports[-imp.Outer - 1];
            return imp.Name;
        }

        public JsonObject ReadExport(int exportIndex)
        {
            var e = Exports[exportIndex];
            var r = new BinaryReader(new MemoryStream(_exp));
            r.BaseStream.Position = e.Offset - _headerSize;
            return ReadProperties(r);
        }

        /// <summary>The tagged properties of an export and the native data serialized after them.</summary>
        public (JsonObject Props, byte[] Tail) ReadExportWithTail(int exportIndex)
        {
            var e = Exports[exportIndex];
            var r = new BinaryReader(new MemoryStream(_exp));
            long start = e.Offset - _headerSize;
            r.BaseStream.Position = start;
            var props = ReadProperties(r);
            long used = r.BaseStream.Position - start;
            return (props, r.ReadBytes((int)Math.Max(0, e.Size - used)));
        }

        /// <summary>Rows of the DataTable in this package.</summary>
        public Dictionary<string, JsonObject> ReadDataTable()
        {
            var e = Exports[0];
            var r = new BinaryReader(new MemoryStream(_exp));
            r.BaseStream.Position = e.Offset - _headerSize;
            ReadProperties(r); // the table's own properties
            r.ReadInt32(); // no guid
            int rows = r.ReadInt32();
            var result = new Dictionary<string, JsonObject>(rows);
            for (int i = 0; i < rows; i++)
            {
                var rowName = Name(r);
                result[rowName] = ReadProperties(r);
            }
            return result;
        }

        /// <summary>DataTable property names carry a GUID suffix (LabelList_8_FC9E...): find a field by its prefix.</summary>
        public static JsonNode? Field(JsonObject row, string name)
        {
            if (row.TryGetPropertyValue(name, out var v)) return v;
            foreach (var (key, value) in row)
                if (key.StartsWith(name + "_", StringComparison.Ordinal)) return value;
            return null;
        }

        private string Name(BinaryReader r)
        {
            int index = r.ReadInt32(), number = r.ReadInt32();
            var n = index >= 0 && index < Names.Count ? Names[index] : $"#{index}";
            return number == 0 ? n : $"{n}_{number - 1}";
        }

        private JsonObject ReadProperties(BinaryReader r)
        {
            var obj = new JsonObject();
            while (true)
            {
                var name = Name(r);
                if (name == "None") break;
                var type = Name(r);
                int size = r.ReadInt32();
                int arrayIndex = r.ReadInt32();
                string? structName = null, inner = null, enumName = null;
                bool boolValue = false;
                switch (type)
                {
                    case "StructProperty": structName = Name(r); r.ReadBytes(16); break;
                    case "BoolProperty": boolValue = r.ReadByte() != 0; break;
                    case "ByteProperty": case "EnumProperty": enumName = Name(r); break;
                    case "ArrayProperty": case "SetProperty": inner = Name(r); break;
                    case "MapProperty": inner = Name(r); Name(r); break;
                }
                if (r.ReadByte() != 0) r.ReadBytes(16); // property guid
                long start = r.BaseStream.Position;
                JsonNode? value;
                try
                {
                    value = type == "BoolProperty" ? boolValue : ReadValue(r, type, size, structName, inner, enumName);
                }
                catch (Exception)
                {
                    value = null;
                }
                r.BaseStream.Position = start + size;
                obj[arrayIndex == 0 ? name : $"{name}[{arrayIndex}]"] = value;
            }
            return obj;
        }

        private JsonNode? ReadValue(BinaryReader r, string type, int size, string? structName, string? inner, string? enumName)
        {
            switch (type)
            {
                case "IntProperty": return r.ReadInt32();
                case "UInt32Property": return r.ReadUInt32();
                case "Int64Property": return r.ReadInt64();
                case "Int16Property": return r.ReadInt16();
                case "UInt16Property": return r.ReadUInt16();
                case "Int8Property": return r.ReadSByte();
                case "FloatProperty": return r.ReadSingle();
                case "NameProperty": return Name(r);
                case "StrProperty": return ReadFString(r);
                case "TextProperty":
                {
                    r.ReadUInt32(); // flags
                    sbyte history = r.ReadSByte();
                    if (history == 0) { ReadFString(r); ReadFString(r); return ReadFString(r); }
                    if (history == -1) return r.ReadInt32() != 0 ? ReadFString(r) : string.Empty;
                    return null;
                }
                case "ObjectProperty": return r.ReadInt32();
                case "ByteProperty": return enumName == "None" || size == 1 ? r.ReadByte() : Name(r);
                case "EnumProperty": return Name(r);
                case "StructProperty": return ReadStruct(r, structName!, size);
                case "ArrayProperty":
                {
                    int count = r.ReadInt32();
                    var arr = new JsonArray();
                    if (inner == "StructProperty")
                    {
                        Name(r); Name(r); r.ReadInt32(); r.ReadInt32(); // inner tag
                        var sn = Name(r); r.ReadBytes(16); if (r.ReadByte() != 0) r.ReadBytes(16);
                        for (int i = 0; i < count; i++) arr.Add(ReadStruct(r, sn, -1));
                    }
                    else
                    {
                        // a ByteProperty array of an enum stores one FName (8 bytes) per item
                        bool enumBytes = inner == "ByteProperty" && count > 0 && size - 4 == count * 8;
                        for (int i = 0; i < count; i++)
                            arr.Add(ReadValue(r, inner!, inner == "ByteProperty" ? (enumBytes ? 8 : 1) : -1, null, null, enumBytes ? "Enum" : "None"));
                    }
                    return arr;
                }
                default: return null;
            }
        }

        private static readonly HashSet<string> NativeStructs = new() { "Guid", "Color", "LinearColor", "IntPoint", "Quat", "Box", "DateTime", "Timespan", "SoftObjectPath", "Vector2D" };

        private JsonNode? ReadStruct(BinaryReader r, string structName, int size)
        {
            switch (structName)
            {
                case "Vector": case "Rotator": return new JsonArray(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            }
            if (NativeStructs.Contains(structName) && size >= 0)
            {
                r.ReadBytes(size);
                return null;
            }
            return ReadProperties(r);
        }

        private static string ReadFString(BinaryReader r)
        {
            int len = r.ReadInt32();
            if (len == 0) return string.Empty;
            if (len < 0) return Encoding.Unicode.GetString(r.ReadBytes(-len * 2)).TrimEnd('\0');
            return Encoding.UTF8.GetString(r.ReadBytes(len)).TrimEnd('\0');
        }
    }
}
