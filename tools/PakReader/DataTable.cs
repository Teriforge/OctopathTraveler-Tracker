using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Minimal reader for UE 4.18 cooked DataTables (.uasset + .uexp): returns rows as JSON objects.
/// Unknown/native values are skipped using the property size.
/// </summary>
static class DataTable
{
    public static JsonObject Read(string uassetPath)
    {
        var asset = File.ReadAllBytes(uassetPath);
        var exp = File.ReadAllBytes(Path.ChangeExtension(uassetPath, ".uexp"));
        var r = new BinaryReader(new MemoryStream(asset));
        r.ReadInt32(); // tag
        int legacy = r.ReadInt32();
        if (legacy != -4) r.ReadInt32(); // legacy UE3 version
        int ue4 = r.ReadInt32();
        if (ue4 == 0) ue4 = int.MaxValue; // unversioned cooked package: latest format
        r.ReadInt32(); // licensee
        int customCount = r.ReadInt32();
        r.ReadBytes(customCount * 20);
        int totalHeaderSize = r.ReadInt32();
        ReadFString(r); // folder
        r.ReadUInt32(); // package flags
        int nameCount = r.ReadInt32(), nameOffset = r.ReadInt32();
        r.ReadInt32(); r.ReadInt32(); // gatherable text
        int exportCount = r.ReadInt32(), exportOffset = r.ReadInt32();

        r.BaseStream.Position = nameOffset;
        var names = new List<string>();
        for (int i = 0; i < nameCount; i++)
        {
            names.Add(ReadFString(r));
            if (ue4 >= 504) r.ReadUInt32(); // hashes
        }

        // first export: serial size / offset
        r.BaseStream.Position = exportOffset;
        r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); r.ReadInt32(); // class, super, template, outer
        r.ReadInt64(); // object name
        r.ReadUInt32(); // flags
        long serialSize = r.ReadInt64(), serialOffset = r.ReadInt64();

        var d = new BinaryReader(new MemoryStream(exp));
        d.BaseStream.Position = serialOffset - totalHeaderSize;
        var ctx = new Ctx(names);
        ReadProperties(d, ctx); // UDataTable's own properties (RowStruct...)
        d.ReadInt32(); // no guid
        int rows = d.ReadInt32();
        var result = new JsonObject();
        for (int i = 0; i < rows; i++)
        {
            var rowName = ctx.Name(d);
            result[rowName] = ReadProperties(d, ctx);
        }
        return result;
    }

    record Ctx(List<string> Names)
    {
        public string Name(BinaryReader r)
        {
            int index = r.ReadInt32(), number = r.ReadInt32();
            var n = index >= 0 && index < Names.Count ? Names[index] : $"#{index}";
            return number == 0 ? n : $"{n}_{number - 1}";
        }
    }

    static JsonObject ReadProperties(BinaryReader r, Ctx ctx)
    {
        var obj = new JsonObject();
        while (true)
        {
            var name = ctx.Name(r);
            if (name == "None") break;
            var type = ctx.Name(r);
            int size = r.ReadInt32();
            int arrayIndex = r.ReadInt32();
            string? structName = null, inner = null, enumName = null;
            bool boolValue = false;
            switch (type)
            {
                case "StructProperty": structName = ctx.Name(r); r.ReadBytes(16); break;
                case "BoolProperty": boolValue = r.ReadByte() != 0; break;
                case "ByteProperty": case "EnumProperty": enumName = ctx.Name(r); break;
                case "ArrayProperty": case "SetProperty": inner = ctx.Name(r); break;
                case "MapProperty": inner = ctx.Name(r); ctx.Name(r); break;
            }
            if (r.ReadByte() != 0) r.ReadBytes(16); // property guid
            long start = r.BaseStream.Position;
            JsonNode? value;
            try
            {
                value = type == "BoolProperty" ? boolValue : ReadValue(r, ctx, type, size, structName, inner, enumName);
            }
            catch (Exception)
            {
                value = $"<{type} {size}B>";
            }
            r.BaseStream.Position = start + size;
            var key = arrayIndex == 0 ? name : $"{name}[{arrayIndex}]";
            obj[key] = value;
        }
        return obj;
    }

    static JsonNode? ReadValue(BinaryReader r, Ctx ctx, string type, int size, string? structName, string? inner, string? enumName)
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
            case "NameProperty": return ctx.Name(r);
            case "StrProperty": return ReadFString(r);
            case "ObjectProperty": case "SoftObjectProperty":
                return type == "ObjectProperty" ? r.ReadInt32() : $"{ctx.Name(r)}|{ReadFString(r)}";
            case "ByteProperty": return enumName == "None" || size == 1 ? r.ReadByte() : ctx.Name(r);
            case "EnumProperty": return ctx.Name(r);
            case "TextProperty": return ReadText(r);
            case "StructProperty": return ReadStruct(r, ctx, structName!, size);
            case "ArrayProperty":
            {
                int count = r.ReadInt32();
                var arr = new JsonArray();
                if (inner == "StructProperty")
                {
                    ctx.Name(r); ctx.Name(r); r.ReadInt32(); r.ReadInt32(); // inner tag: name, type, size, index
                    var sn = ctx.Name(r); r.ReadBytes(16); if (r.ReadByte() != 0) r.ReadBytes(16);
                    for (int i = 0; i < count; i++) arr.Add(ReadStruct(r, ctx, sn, -1));
                }
                else
                {
                    for (int i = 0; i < count; i++)
                        arr.Add(ReadValue(r, ctx, inner!, inner == "ByteProperty" ? 1 : -1, null, null, "None"));
                }
                return arr;
            }
            default: return $"<{type} {size}B>";
        }
    }

    static readonly HashSet<string> NativeStructs = new() { "Vector", "Vector2D", "Rotator", "Guid", "Color", "LinearColor", "IntPoint", "Quat", "Box", "DateTime", "Timespan", "SoftObjectPath" };

    static JsonNode? ReadStruct(BinaryReader r, Ctx ctx, string structName, int size)
    {
        switch (structName)
        {
            case "Vector": return new JsonArray(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            case "Vector2D": return new JsonArray(r.ReadSingle(), r.ReadSingle());
            case "IntPoint": return new JsonArray(r.ReadInt32(), r.ReadInt32());
            case "Color": return BitConverter.ToString(r.ReadBytes(4));
            case "LinearColor": return new JsonArray(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            case "Guid": return BitConverter.ToString(r.ReadBytes(16));
        }
        if (NativeStructs.Contains(structName) && size >= 0) { r.ReadBytes(size); return $"<{structName}>"; }
        return ReadProperties(r, ctx);
    }

    static JsonNode? ReadText(BinaryReader r)
    {
        r.ReadUInt32(); // flags
        sbyte history = r.ReadSByte();
        if (history == 0) // Base: namespace, key, source string
        {
            var ns = ReadFString(r); var key = ReadFString(r); var src = ReadFString(r);
            return src;
        }
        if (history == -1) // None
        {
            if (r.ReadInt32() != 0) return ReadFString(r);
            return "";
        }
        return $"<text history {history}>";
    }

    public static string ReadFString(BinaryReader r)
    {
        int len = r.ReadInt32();
        if (len == 0) return "";
        if (len < 0) return Encoding.Unicode.GetString(r.ReadBytes(-len * 2)).TrimEnd('\0');
        return Encoding.UTF8.GetString(r.ReadBytes(len)).TrimEnd('\0');
    }
}
