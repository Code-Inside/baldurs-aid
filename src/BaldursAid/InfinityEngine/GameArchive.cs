using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BaldursAid.InfinityEngine;

/// <summary>
/// Minimal reader for the resources of an Infinity Engine game (BG2:EE): the KEY index, the BIFF archives
/// it points to, files in the override folder and the TLK string tables.
/// </summary>
internal sealed class GameArchive
{
    /// <summary>Steam default location, used when the environment variable BG2EE_PATH is not set.</summary>
    public const string DefaultPath = @"C:\Program Files (x86)\Steam\steamapps\common\Baldur's Gate II Enhanced Edition";

    public const string DefaultLanguage = "de_DE";

    private static readonly Dictionary<string, int> TypeCodes = new()
    {
        ["BMP"] = 0x001, ["WAV"] = 0x004, ["BAM"] = 0x3E8, ["WED"] = 0x3E9, ["CHU"] = 0x3EA, ["TIS"] = 0x3EB,
        ["MOS"] = 0x3EC, ["ITM"] = 0x3ED, ["SPL"] = 0x3EE, ["BCS"] = 0x3EF, ["IDS"] = 0x3F0, ["CRE"] = 0x3F1,
        ["ARE"] = 0x3F2, ["DLG"] = 0x3F3, ["2DA"] = 0x3F4, ["GAM"] = 0x3F5, ["STO"] = 0x3F6, ["WMP"] = 0x3F7,
        ["EFF"] = 0x3F8, ["VVC"] = 0x3FB, ["VEF"] = 0x3FC, ["PRO"] = 0x3FD, ["PVRZ"] = 0x404, ["INI"] = 0x802,
    };

    private sealed record Bif(SafeFileHandle Handle, Dictionary<int, (long Offset, int Size)> Files);

    private readonly Dictionary<(string Name, int Type), (int Bif, int Index)> _resources = [];
    private readonly List<string> _bifNames = [];
    private readonly Dictionary<int, Bif> _bifs = [];
    private readonly Dictionary<string, byte[]> _talkTables = [];

    public string Root { get; }

    public GameArchive(string? root = null)
    {
        var configured = Environment.GetEnvironmentVariable("BG2EE_PATH");
        Root = root ?? (string.IsNullOrWhiteSpace(configured) ? DefaultPath : configured);
        var keyPath = Path.Combine(Root, "chitin.key");
        if (!File.Exists(keyPath))
        {
            throw new FileNotFoundException($"No game found in '{Root}'. Set BG2EE_PATH to the game folder.", keyPath);
        }

        var key = File.ReadAllBytes(keyPath);
        int bifCount = (int)key.U32(8), resourceCount = (int)key.U32(12), bifTable = (int)key.U32(16), resourceTable = (int)key.U32(20);
        for (var i = 0; i < bifCount; i++)
        {
            var entry = bifTable + 12 * i;
            int nameOffset = (int)key.U32(entry + 4), nameLength = key.U16(entry + 8);
            var name = Encoding.Latin1.GetString(key, nameOffset, nameLength).TrimEnd('\0');
            _bifNames.Add(name.Replace('\\', '/'));
        }
        for (var i = 0; i < resourceCount; i++)
        {
            var entry = resourceTable + 14 * i;
            var locator = key.U32(entry + 10);
            _resources[(key.ResRef(entry), key.U16(entry + 8))] = ((int)(locator >> 20), (int)(locator & 0x3FFF));
        }
    }

    /// <summary>All resource names of one type, sorted.</summary>
    public List<string> Names(string type)
    {
        var code = TypeCodes[type];
        return _resources.Keys.Where(k => k.Type == code).Select(k => k.Name).Order(StringComparer.Ordinal).ToList();
    }

    public bool Has(string name, string type) =>
        _resources.ContainsKey((name.ToUpperInvariant(), TypeCodes[type])) || File.Exists(OverridePath(name, type));

    /// <summary>True if an effect of that name exists, as a bare animation or with display options.</summary>
    public bool HasGraphic(string name) => Has(name, "BAM") || Has(name, "VVC");

    /// <summary>Content of a resource, or null if the game has none of that name. The override folder wins.</summary>
    public byte[]? Get(string name, string type)
    {
        var overridePath = OverridePath(name, type);
        if (File.Exists(overridePath))
        {
            return File.ReadAllBytes(overridePath);
        }
        if (!_resources.TryGetValue((name.ToUpperInvariant(), TypeCodes[type]), out var location))
        {
            return null;
        }
        var bif = OpenBif(location.Bif);
        var (offset, size) = bif.Files[location.Index];
        var data = new byte[size];
        RandomAccess.Read(bif.Handle, data, offset);
        return data;
    }

    public byte[] Require(string name, string type) =>
        Get(name, type) ?? throw new InvalidDataException($"Resource {name}.{type} does not exist");

    /// <summary>A text resource (2DA, IDS, INI), or null if it does not exist.</summary>
    public string? Text(string name, string type) => Get(name, type) is { } data ? Encoding.Latin1.GetString(data) : null;

    /// <summary>Text of a string reference in the given language folder (lang/de_DE, lang/en_US ...).</summary>
    public string String(uint reference, string language = DefaultLanguage)
    {
        if (!_talkTables.TryGetValue(language, out var table))
        {
            _talkTables[language] = table = File.ReadAllBytes(Path.Combine(Root, "lang", language, "dialog.tlk"));
        }
        uint count = table.U32(10), strings = table.U32(14);
        if (reference >= count)
        {
            return "";
        }
        var entry = 18 + 26 * (int)reference;
        return Encoding.UTF8.GetString(table, (int)(strings + table.U32(entry + 18)), (int)table.U32(entry + 22));
    }

    private string OverridePath(string name, string type) => Path.Combine(Root, "override", $"{name}.{type}");

    private Bif OpenBif(int index)
    {
        if (_bifs.TryGetValue(index, out var bif))
        {
            return bif;
        }
        var handle = File.OpenHandle(Path.Combine(Root, _bifNames[index]));
        var header = new byte[20];
        RandomAccess.Read(handle, header, 0);
        if (Encoding.ASCII.GetString(header, 0, 8) != "BIFFV1  ")
        {
            throw new InvalidDataException($"{_bifNames[index]} is not a BIFF V1 archive");
        }
        var entries = new byte[16 * (int)header.U32(8)];
        RandomAccess.Read(handle, entries, header.U32(16));
        var files = new Dictionary<int, (long, int)>();
        for (var o = 0; o < entries.Length; o += 16)
        {
            files[(int)(entries.U32(o) & 0x3FFF)] = (entries.U32(o + 4), (int)entries.U32(o + 8));
        }
        return _bifs[index] = new Bif(handle, files);
    }
}
