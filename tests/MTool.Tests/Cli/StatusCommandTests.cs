using System.Text.Json;
using MTool.App.Cli;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Tests.Fakes;

namespace MTool.Tests.Cli;

public sealed class StatusCommandTests
{
    private static readonly DateTimeOffset At = new(2027, 1, 1, 22, 0, 0, TimeSpan.FromHours(3));

    private static JsonElement Status(FakeEcRegisters? ec = null, DeviceMatch? match = null)
    {
        ec ??= P65Memory.FactorySnapshot();
        var layout = TestLayouts.P65.WithoutPortFeatures();
        var json = StatusCommand.Format(new P65Device(ec, layout), _ => match ?? DeviceMatch.None, ec, layout, "1.2.3", At);
        return JsonDocument.Parse(json).RootElement;
    }

    [Theory]
    [InlineData(true, "--status", "--json")]
    [InlineData(false, "--status")]
    [InlineData(false, "--json")]
    [InlineData(false, "--status", "--json", "--json")]
    public void Only_the_full_command_is_taken(bool expected, params string[] args) =>
        StatusCommand.IsRequested(args).Should().Be(expected);

    [Fact]
    public void The_status_has_exactly_these_fields()
    {
        var match = new DeviceMatch(MatchKind.Exact, "msi-p65-creator-9se", "MSI P65 Creator 9SE");

        JsonSerializer.Serialize(Status(match: match)).Should().Be(string.Concat(
            """{"schemaVersion":1,"appVersion":"1.2.3","time":"2027-01-01T22:00:00\u002B03:00",""",
            """ "firmware":{"version":"16Q4EMS2.107","date":"05132019","match":"exact","recordId":"msi-p65-creator-9se"},""".Trim(),
            $$""" "cpu":{"temperatureC":60,"fanTargetPercent":50,"fanRpm":{{RpmCodec.ToRpm(0, 157)}}},""".Trim(),
            """ "gpu":{"temperatureC":46,"fanTargetPercent":0,"fanRpm":0},""".Trim(),
            """ "performanceMode":{"mode":"high","raw":"0xC0"},"fanMode":{"mode":"advanced","raw":"0x8D"}}""".Trim()));
    }

    [Fact]
    public void What_the_record_does_not_know_is_null_and_keeps_its_raw_byte()
    {
        var ec = P65Memory.FactorySnapshot();
        ec.Load(0x68, 0xFF);
        ec.Load(0xF2, 0x81);

        var status = Status(ec);

        status.GetProperty("cpu").GetProperty("temperatureC").ValueKind.Should().Be(JsonValueKind.Null);
        status.GetProperty("performanceMode").GetProperty("mode").ValueKind.Should().Be(JsonValueKind.Null);
        status.GetProperty("performanceMode").GetProperty("raw").GetString().Should().Be("0x81");
        status.GetProperty("firmware").GetProperty("match").GetString().Should().Be("none");
    }
}
