#:project ../../src/MTool.Core/MTool.Core.csproj
#:property PublishAot=false

// Extracts the WMI2 and WMI1 firmware lists from msi-ec's msi-ec.c (plans asama15 §4.1, asama17). Facts
// only: firmware strings, and for WMI1 each group's mode bytes. Comments, model names and code are never
// carried over. Usage (from the repository root):
//   dotnet run tools/msiec-import/msiec-import.cs -- <msi-ec.c> <commit sha> <wmi2 output.json> <wmi1 output.json>

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MTool.Core;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;

if (args.Length != 4 || !Regex.IsMatch(args[1], "^[0-9a-f]{40}$"))
{
    Console.Error.WriteLine("Usage: msiec-import <msi-ec.c> <40-character commit sha> <wmi2 output.json> <wmi1 output.json>");
    return 2;
}

var (sourcePath, commit, wmi2Path, wmi1Path) = (args[0], args[1], args[2], args[3]);

try
{
    var code = CSource.StripComments(File.ReadAllText(sourcePath));
    var catalog = DeviceConfigLoader.LoadEmbedded(new ConsoleLog());

    var configs = CSource.Configs(code, "G2");
    G2Facts.CheckAllAgree(configs);
    var wmi2Json = Output.BuildWmi2(CSource.Firmware(code, configs), commit, configs.Select(c => c.Name), wmi2Path);

    var groups = CSource.Configs(code, "G1").Select(c => G1Facts.Of(c, CSource.Firmware(code, [c]))).ToList();
    var wmi1Json = Output.BuildWmi1(groups, commit, wmi1Path);

    // The app's own rules decide: a list the app would refuse is never written.
    var wmi2 = Wmi2FirmwareList.Load(wmi2Json, catalog);
    var wmi1 = Wmi1FirmwareList.Load(wmi1Json, catalog);
    var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    File.WriteAllText(wmi2Path, wmi2Json, utf8);
    File.WriteAllText(wmi1Path, wmi1Json, utf8);
    Console.WriteLine($"WMI2: {configs.Count} configs, {wmi2.Families.Count} families (+{wmi2.AddedFamilies.Count} added by hand), {wmi2.Exact.Count} exact -> {wmi2Path}");
    Console.WriteLine($"WMI1: {wmi1.Groups.Count} groups, {wmi1.Groups.Sum(g => g.Families.Count)} families -> {wmi1Path}");
    return 0;
}
catch (Exception ex) when (ex is ImportException or InvalidDataException or JsonException or IOException
    or UnauthorizedAccessException or InvalidOperationException)
{
    Console.Error.WriteLine($"Import stopped: {ex.Message}");
    return 1;
}

sealed class ImportException(string message) : Exception(message);

sealed class ConsoleLog : IAppLog
{
    public void Info(string message) => Console.WriteLine(message);

    public void Warn(string message) => Console.Error.WriteLine($"WARN {message}");

    public void Error(string message, Exception? exception = null) =>
        Console.Error.WriteLine(exception is null ? $"ERROR {message}" : $"ERROR {message} {exception.Message}");
}

sealed record EcConfig(string Name, string AllowedArray, string Body);

static partial class CSource
{
    [GeneratedRegex(@"static\s+struct\s+msi_ec_conf\s+CONF_(G[12]_\d+)\s+__initdata\s*=\s*\{")]
    private static partial Regex ConfigStart();

    [GeneratedRegex(@"\.allowed_fw\s*=\s*(ALLOWED_FW_G[12]_\d+)\s*,")]
    private static partial Regex AllowedField();

    [GeneratedRegex(@"""([^""\\]*)""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\bCONF_(G[12]_\d+)\b")]
    private static partial Regex AnyConfigName();

    /// <summary>Drops // and /* */ comments outside string and character literals.</summary>
    public static string StripComments(string code)
    {
        var result = new StringBuilder(code.Length);
        for (var i = 0; i < code.Length; i++)
        {
            if (code[i] is '"' or '\'')
            {
                var end = LiteralEnd(code, i);
                result.Append(code, i, end - i + 1);
                i = end;
            }
            else if (code.AsSpan(i).StartsWith("//"))
            {
                i = code.IndexOf('\n', i) is var nl and >= 0 ? nl - 1 : code.Length;
            }
            else if (code.AsSpan(i).StartsWith("/*"))
            {
                var close = code.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close >= 0 ? close + 1 : throw new ImportException("A /* comment is never closed.");
                result.Append(' ');
            }
            else
            {
                result.Append(code[i]);
            }
        }

        return result.ToString();
    }

    /// <param name="generation">"G1" (WMI1) or "G2" (WMI2).</param>
    public static IReadOnlyList<EcConfig> Configs(string code, string generation)
    {
        var all = ConfigStart().Matches(code).Select(m =>
        {
            var body = Block(code, m.Index + m.Length - 1);
            var allowed = AllowedField().Match(body) is { Success: true } a
                ? a.Groups[1].Value
                : throw new ImportException($"CONF_{m.Groups[1].Value} names no ALLOWED_FW_* list.");
            return new EcConfig(m.Groups[1].Value, allowed, body);
        }).ToList();

        // A config declared in a form the pattern above misses would silently drop its firmware.
        var unparsed = AnyConfigName().Matches(code).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)
            .Except(all.Select(c => c.Name), StringComparer.Ordinal).ToList();
        if (unparsed.Count > 0)
        {
            throw new ImportException($"Named but not parsed (declaration form not recognised): {string.Join(", ", unparsed.Select(n => $"CONF_{n}"))}.");
        }

        var configs = all.Where(c => c.Name.StartsWith($"{generation}_", StringComparison.Ordinal)).ToList();
        return configs.Count > 0 ? configs : throw new ImportException($"No CONF_{generation}_* config found.");
    }

    public static IReadOnlyList<string> Firmware(string code, IReadOnlyList<EcConfig> configs)
    {
        var claims = new List<(string Firmware, string Array)>();
        foreach (var array in configs.Select(c => c.AllowedArray).Distinct(StringComparer.Ordinal))
        {
            var body = AllowedArray(code, array);
            if (body.Contains('\\'))
            {
                throw new ImportException($"{array} has an escape sequence; firmware strings never do.");
            }

            var strings = StringLiteral().Matches(body).Select(m => m.Groups[1].Value).ToList();
            claims.AddRange(strings.Count > 0 ? strings.Select(s => (s, array)) : throw new ImportException($"{array} lists no firmware."));
        }

        var repeated = claims.GroupBy(c => c.Firmware, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} ({string.Join(", ", g.Select(c => c.Array))})").ToList();
        if (repeated.Count > 0)
        {
            throw new ImportException($"Firmware listed more than once: {string.Join("; ", repeated)}.");
        }

        return [.. claims.Select(c => c.Firmware)];
    }

    /// <summary>The text of a { } block whose opening brace is at <paramref name="open"/>, without the braces.</summary>
    public static string Block(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] is '"' or '\'')
            {
                i = LiteralEnd(code, i);
            }
            else if (code[i] == '{')
            {
                depth++;
            }
            else if (code[i] == '}' && --depth == 0)
            {
                return code[(open + 1)..i];
            }
        }

        throw new ImportException("A { block is never closed.");
    }

    private static string AllowedArray(string code, string name)
    {
        var start = Regex.Match(code, $@"static\s+const\s+char\s+\*\s*{Regex.Escape(name)}\s*\[\]\s+__initconst\s*=\s*\{{");
        return start.Success
            ? Block(code, start.Index + start.Length - 1)
            : throw new ImportException($"{name} not found (or its declaration form is not recognised).");
    }

    private static int LiteralEnd(string code, int open)
    {
        for (var i = open + 1; i < code.Length; i++)
        {
            if (code[i] == '\\')
            {
                i++;
            }
            else if (code[i] == code[open])
            {
                return i;
            }
        }

        throw new ImportException("A string literal is never closed.");
    }
}

/// <summary>
/// The five features every G2 config must state the same way, and the same way as M-Tool's code; if
/// one differs the import stops instead of merging (a split is a separate decision).
/// </summary>
static partial class G2Facts
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\.charge_control_address\s*=\s*(0x[0-9a-fA-F]+)\s*,")]
    private static partial Regex ChargeAddress();

    [GeneratedRegex(@"0[xX][0-9a-fA-F]+")]
    private static partial Regex HexLiteral();

    private static readonly string Expected = string.Join(" | ",
        $"charge={Hex(Wmi2WriteCeiling.ChargeLimitRegister)}",
        $"cooler_boost=.address={Hex(Wmi2WriteCeiling.CoolerBoostRegister)},.bit={System.Numerics.BitOperations.Log2(Wmi2WriteCeiling.CoolerBoostMask)},",
        $"shift_mode=.address={Hex(Wmi2WriteCeiling.PerformanceRegister)},.modes={{"
            + $"{{SM_TURBO_NAME,{Hex(Wmi2WriteCeiling.StandardPerformance[PerformanceMode.High])}}},"
            + $"{{SM_ECO_NAME,{Hex(Wmi2WriteCeiling.StandardPerformance[PerformanceMode.Eco])}}},"
            + $"{{SM_COMFORT_NAME,{Hex(Wmi2WriteCeiling.StandardPerformance[PerformanceMode.Balanced])}}},MSI_EC_MODE_NULL}},",
        "super_battery=.address=0xeb,.mask=0x0f,", // deferred; checked so a change is noticed
        $"fan_mode=.address={Hex(Wmi2WriteCeiling.FanModeRegister)},.modes={{"
            + $"{{FM_AUTO_NAME,{Hex(Wmi2WriteCeiling.FanModeValues[Wmi2FanMode.Auto])}}},"
            + $"{{FM_SILENT_NAME,{Hex(Wmi2WriteCeiling.FanModeValues[Wmi2FanMode.Silent])}}},"
            + "{FM_ADVANCED_NAME,0x8d},MSI_EC_MODE_NULL},");

    public static string Of(string config, string body)
    {
        return string.Join(" | ",
            $"charge={Charge(body)}",
            $"cooler_boost={Field(config, body, "cooler_boost")}",
            $"shift_mode={Field(config, body, "shift_mode")}",
            $"super_battery={Field(config, body, "super_battery")}",
            $"fan_mode={Field(config, body, "fan_mode")}");
    }

    public static void CheckAllAgree(IReadOnlyList<EcConfig> configs)
    {
        var differing = configs.Select(c => (c.Name, Facts: Of(c.Name, c.Body))).Where(c => c.Facts != Expected).ToList();
        if (differing.Count > 0)
        {
            throw new ImportException("These configs differ from M-Tool's WMI2 map: "
                + string.Join("; ", differing.Select(c => $"CONF_{c.Name}: {c.Facts}")) + $". Expected: {Expected}");
        }
    }

    internal static string Field(string config, string body, string name)
    {
        var start = Regex.Match(body, $@"\.{name}\s*=\s*\{{");
        return start.Success
            ? HexLiteral().Replace(Whitespace().Replace(CSource.Block(body, start.Index + start.Length - 1), ""), m => m.Value.ToLowerInvariant())
            : throw new ImportException($"CONF_{config} has no .{name}.");
    }

    internal static string Charge(string body) =>
        ChargeAddress().Match(body) is { Success: true } c ? c.Groups[1].Value.ToLowerInvariant() : "missing";

    private static string Hex(byte value) => $"0x{value:x2}";
}

/// <summary>
/// One WMI1 group's mode bytes. The addresses, Cooler Boost and the charge limit register must be the ones in
/// M-Tool's code; an unknown mode name stops the import instead of being dropped.
/// </summary>
static partial class G1Facts
{
    private const string Unsupported = "missing"; // .charge_control_address = MSI_EC_ADDR_UNSUPP

    [GeneratedRegex(@"\{(\w+),(0x[0-9a-f]+)\}")]
    private static partial Regex Mode();

    public static Wmi1Group Of(EcConfig config, IReadOnlyList<string> families)
    {
        Require(config, "cooler_boost", ".address=0x98,.bit=7,");
        var charge = G2Facts.Charge(config.Body);
        if (charge is not ("0xef" or Unsupported))
        {
            throw new ImportException($"CONF_{config.Name}: charge limit at {charge}, expected 0xef.");
        }

        var performance = Modes<PerformanceMode>(config, "shift_mode", Wmi1WriteCeiling.PerformanceRegister, name => name switch
        {
            "SM_TURBO_NAME" => PerformanceMode.Turbo,
            "SM_SPORT_NAME" => PerformanceMode.High,
            "SM_COMFORT_NAME" => PerformanceMode.Balanced,
            "SM_ECO_NAME" => PerformanceMode.Eco,
            _ => (PerformanceMode?)null,
        });
        var fan = Modes<FanMode>(config, "fan_mode", Wmi1WriteCeiling.FanModeRegister, name => name switch
        {
            "FM_AUTO_NAME" => (FanMode?)FanMode.Auto,
            "FM_SILENT_NAME" => FanMode.Silent,
            "FM_ADVANCED_NAME" => FanMode.Advanced,
            "FM_BASIC_NAME" => null, // M-Tool has no such mode; the byte only counts as known (Wmi1LayoutCheck)
            _ => throw new ImportException($"CONF_{config.Name}: unknown fan mode {name}."),
        });
        return new Wmi1Group(config.Name, families, performance, fan, ChargeLimit: charge != Unsupported);
    }

    private static Dictionary<T, byte> Modes<T>(EcConfig config, string field, byte register, Func<string, T?> modeOf)
        where T : struct
    {
        var text = G2Facts.Field(config.Name, config.Body, field);
        if (!text.StartsWith($".address=0x{register:x2},", StringComparison.Ordinal))
        {
            throw new ImportException($"CONF_{config.Name}: {field} is not at 0x{register:x2}: {text}");
        }

        var modes = new Dictionary<T, byte>();
        foreach (Match match in Mode().Matches(text))
        {
            var name = match.Groups[1].Value;
            if (modeOf(name) is { } mode)
            {
                modes.Add(mode, Convert.ToByte(match.Groups[2].Value, 16));
            }
            else if (name != "FM_BASIC_NAME")
            {
                throw new ImportException($"CONF_{config.Name}: unknown {field} name {name}.");
            }
        }

        return modes;
    }

    private static void Require(EcConfig config, string field, string expected)
    {
        var text = G2Facts.Field(config.Name, config.Body, field);
        if (text != expected)
        {
            throw new ImportException($"CONF_{config.Name}: {field} is {text}, expected {expected}");
        }
    }
}

static class Output
{
    private const string MsiEcSourcePrefix = "msi-ec ";

    // Relaxed escaping keeps hand-written source lines readable ('&', '+', '<' stay as they are).
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// msi-ec lists families since December 2026; full strings only before that. The full strings already in the
    /// file stay (they say which versions were seen), and so do the parts written by hand.
    /// </summary>
    public static string BuildWmi2(IReadOnlyList<string> firmware, string commit, IEnumerable<string> configNames, string path)
    {
        var existing = Existing(path);
        var families = firmware.Select(Family).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var exact = firmware.Where(f => f.Length == Wmi2FirmwareList.FirmwareLength)
            .Concat(Strings(existing["exact"])).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var root = new JsonObject
        {
            ["schemaVersion"] = Wmi2FirmwareList.SupportedSchemaVersion,
            ["sources"] = Sources(existing, commit, configNames, "WMI2 firmware strings"),
            ["exact"] = Array(exact),
            ["families"] = Array(families),
            ["addedFamilies"] = existing["addedFamilies"]?.DeepClone() ?? new JsonObject(),
            ["singleFan"] = existing["singleFan"]?.DeepClone() ?? new JsonObject(),
            ["familyOverrides"] = existing["familyOverrides"]?.DeepClone() ?? new JsonObject(),
            ["confirmed"] = existing["confirmed"]?.DeepClone() ?? new JsonObject(),
        };
        return root.ToJsonString(Indented) + "\n";
    }

    public static string BuildWmi1(IReadOnlyList<Wmi1Group> groups, string commit, string path)
    {
        var existing = Existing(path);
        var root = new JsonObject
        {
            ["schemaVersion"] = Wmi1FirmwareList.SupportedSchemaVersion,
            ["sources"] = Sources(existing, commit, groups.Select(g => g.Id), "WMI1 firmware strings and mode bytes"),
            ["groups"] = new JsonArray([.. groups.Select(Group)]),
            ["singleFan"] = existing["singleFan"]?.DeepClone() ?? new JsonObject(),
            ["confirmed"] = existing["confirmed"]?.DeepClone() ?? new JsonObject(),
        };
        return root.ToJsonString(Indented) + "\n";
    }

    private static JsonObject Group(Wmi1Group group) => new()
    {
        ["id"] = group.Id,
        ["families"] = Array(group.Families.Order(StringComparer.Ordinal)),
        ["performance"] = Bytes(group.Performance.OrderBy(m => m.Key).Select(m => (m.Key.ToString(), m.Value))),
        ["fanModes"] = Bytes(group.FanModes.OrderBy(m => m.Key).Select(m => (m.Key.ToString(), m.Value))),
        ["chargeLimit"] = group.ChargeLimit,
    };

    private static JsonObject Bytes(IEnumerable<(string Name, byte Value)> modes) =>
        new(modes.Select(m => KeyValuePair.Create(JsonNamingPolicy.CamelCase.ConvertName(m.Name), (JsonNode?)JsonValue.Create($"0x{m.Value:X2}"))));

    private static JsonObject Existing(string path) =>
        !File.Exists(path) ? new JsonObject()
        : JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new ImportException($"{path} is not a JSON object.");

    private static JsonArray Sources(JsonObject existing, string commit, IEnumerable<string> configNames, string what)
    {
        var msiEc = $"{MsiEcSourcePrefix}{commit[..7]}, {string.Join(", ", configNames.Select(n => $"CONF_{n}"))}: "
            + $"{what}, extracted by tools/msiec-import (GPL-2.0-or-later; facts only)";
        return Array(Strings(existing["sources"]).Where(s => !s.StartsWith(MsiEcSourcePrefix, StringComparison.Ordinal)).Prepend(msiEc));
    }

    private static string Family(string firmware) =>
        firmware.Length >= DeviceConfigValidator.FamilyLength ? firmware[..DeviceConfigValidator.FamilyLength] : firmware;

    private static IEnumerable<string> Strings(JsonNode? node) => node?.AsArray().Select(s => s?.GetValue<string>() ?? "") ?? [];

    private static JsonArray Array(IEnumerable<string> items) => new([.. items.Select(i => JsonValue.Create(i))]);
}
