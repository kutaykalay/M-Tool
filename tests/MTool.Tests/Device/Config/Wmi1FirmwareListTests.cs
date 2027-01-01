using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Tests.Fakes;

namespace MTool.Tests.Device.Config;

/// <summary>The WMI1 laptops with experimental control (plan asama17): the embedded msi-ec list and the rules it must pass.</summary>
public class Wmi1FirmwareListTests
{
    private const string ValidJson = """
        {
          "schemaVersion": 1,
          "sources": ["msi-ec 92102fc"],
          "groups": [
            {
              "id": "G1_7",
              "families": ["16R5EMS1.1"],
              "performance": { "high": "0xC0", "balanced": "0xC1", "eco": "0xC2", "turbo": "0xC4" },
              "fanModes": { "auto": "0x0D", "advanced": "0x8D", "silent": "0x1D" },
              "chargeLimit": true
            }
          ],
          "confirmed": {}
        }
        """;

    private static readonly IReadOnlyList<DeviceConfig> Catalog = DeviceConfigLoader.LoadEmbedded(new ListLog());

    private static readonly Wmi1FirmwareList Embedded = Wmi1FirmwareList.LoadEmbedded(Catalog, new ListLog())!;

    private static FirmwareInfo Fw(string version) => new(version, "");

    private static string Json(string from, string to)
    {
        ValidJson.Should().Contain(from);
        return ValidJson.Replace(from, to, StringComparison.Ordinal);
    }

    private static void Rejects(string from, string to, string pattern)
    {
        var load = () => Wmi1FirmwareList.Load(Json(from, to), Catalog);

        load.Should().Throw<InvalidDataException>().WithMessage($"*{pattern}*");
    }

    [Fact]
    public void The_embedded_list_is_the_reviewed_one()
    {
        // msi-ec 92102fc; a re-import that changes a family or a byte updates this hash after review.
        Embedded.Groups.Should().HaveCount(13);
        Embedded.Groups.Sum(g => g.Families.Count).Should().Be(61);
        Embedded.Confirmed.Should().BeEmpty("no owner has reported on the controls yet");
        var lines = Embedded.Groups.SelectMany(g => g.Families.Select(f =>
            $"{f} {Bytes(g.Performance)} {Bytes(g.FanModes)} {g.ChargeLimit}")).Order(StringComparer.Ordinal);
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).Should().Be("ef5c64e4ff8954a5d6bd623f826802dc401db73509d61e4017a18d3834f7d5c6");

        static string Bytes<T>(IReadOnlyDictionary<T, byte> modes) =>
            string.Join(' ', modes.OrderBy(m => JsonNamingPolicy.CamelCase.ConvertName(m.Key!.ToString()!), StringComparer.Ordinal).Select(m => $"0x{m.Value:X2}"));
    }

    [Theory]
    [InlineData("16R5EMS1.102", "G1_7")] // GF63 Thin 10SC (reports #6, #18)
    [InlineData("16R5EMS1.199", "G1_7")]
    [InlineData("17F2EMS1.105", "G1_1")] // GF75 Thin 9SC (report #10)
    [InlineData("17E8EMS1.101", "G1_1")] // GL75 Leopard (report #12)
    [InlineData("16P5EMS1.103", "G1_10")]
    public void A_listed_laptop_has_its_group(string firmware, string group)
    {
        Embedded.GroupOf(Fw(firmware))!.Id.Should().Be(group);
    }

    [Theory]
    [InlineData("16Q4EMS2.107")] // the P65 keeps its own record
    [InlineData("16Q4EMS2.108")]
    [InlineData("17E2EMS1.109")] // report #5: in no source
    [InlineData("16P1EMS1.101")] // report #7: in no source
    [InlineData("16R5EMS1.1")] // cut off
    [InlineData("16R5EMS1.10\n")]
    [InlineData("")]
    public void Anything_else_has_none(string firmware)
    {
        Embedded.GroupOf(Fw(firmware)).Should().BeNull();
        Embedded.GroupOf(null).Should().BeNull();
    }

    [Fact]
    public void The_verified_firmware_has_no_group_even_when_a_bad_list_names_it()
    {
        var list = Wmi1FirmwareList.Parse(Json("16R5EMS1.1", "16Q4EMS2.1"));

        list.GroupOf(Fw("16Q4EMS2.107")).Should().BeNull();
        Wmi1FirmwareList.Validate(list, []).Should().Contain(e => e.Contains("write-verified"));
    }

    [Fact]
    public void Only_a_confirmed_family_is_confirmed()
    {
        var list = Wmi1FirmwareList.Load(Json("\"confirmed\": {}", "\"confirmed\": { \"16R5EMS1.1\": \"M-Tool-reports #99\" }"), Catalog);

        list.IsConfirmed(Fw("16R5EMS1.102")).Should().BeTrue();
        Embedded.IsConfirmed(Fw("16R5EMS1.102")).Should().BeFalse();
    }

    [Fact]
    public void One_fan_is_said_only_where_a_source_shows_it()
    {
        Embedded.SingleFan.Should().BeEquivalentTo(new Dictionary<string, string> { ["16R3EMS1.1"] = "GhostDeck #368" });
        Embedded.IsSingleFan(Fw("16R3EMS1.104")).Should().BeTrue();
        Embedded.IsSingleFan(Fw("16R5EMS1.102")).Should().BeFalse("two reports show no GPU fan speed, but no source says one fan");
        Embedded.IsSingleFan(null).Should().BeFalse();
    }

    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2", "schemaVersion")]
    [InlineData("[\"msi-ec 92102fc\"]", "[]", "sources")]
    [InlineData("\"16R5EMS1.1\"", "\"16R5EMS1\"", "10 characters")]
    [InlineData("[\"16R5EMS1.1\"]", "[\"16R5EMS1.1\", \"16R5EMS1.1\"]", "listed twice")]
    [InlineData("[\"16R5EMS1.1\"]", "[]", "no family")]
    [InlineData("\"turbo\": \"0xC4\"", "\"turbo\": \"0xC5\"", "0xC5")]
    [InlineData("\"high\": \"0xC0\"", "\"high\": \"0xC4\"", "0xC4")] // no swapped meanings
    [InlineData("\"balanced\": \"0xC1\", ", "", "no balanced")]
    [InlineData("\"auto\": \"0x0D\", ", "", "no auto")]
    [InlineData("\"silent\": \"0x1D\"", "\"silent\": \"0x8D\"", "0x8D")]
    [InlineData("\"advanced\": \"0x8D\"", "\"advanced\": \"0x00\"", "0x00")]
    [InlineData("\"confirmed\": {}", "\"confirmed\": { \"1822EMS1.1\": \"#99\" }", "confirmed")]
    [InlineData("\"confirmed\": {}", "\"singleFan\": { \"1822EMS1.1\": \"#99\" }, \"confirmed\": {}", "singleFan")]
    [InlineData("\"confirmed\": {}", "\"singleFan\": { \"16R5EMS1.1\": \"\" }, \"confirmed\": {}", "where it comes from")]
    public void Rejects_a_list_that_breaks_a_rule(string from, string to, string pattern) => Rejects(from, to, pattern);

    [Theory]
    [InlineData("\"groups\"", "\"group\"")]
    [InlineData("\"turbo\"", "\"extreme\"")]
    [InlineData("\"0xC4\"", "196")]
    [InlineData("\"confirmed\": {}", "\"confirmed\": null")]
    public void Parse_rejects_anything_but_the_exact_shape(string from, string to)
    {
        var parse = () => Wmi1FirmwareList.Load(Json(from, to), Catalog);

        parse.Should().Throw<Exception>().Where(e => e is JsonException || e is InvalidDataException);
    }

    [Fact]
    public void A_list_that_does_not_load_is_logged_and_there_is_none()
    {
        var log = new ListLog();

        Wmi1FirmwareList.TryLoad(() => throw new InvalidDataException("rule broken"), log).Should().BeNull();

        log.Lines.Should().ContainSingle().Which.Should().StartWith("ERROR");
    }
}
