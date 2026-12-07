using System.Text.Json;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Diagnostics;
using MTool.Core.Ec;
using MTool.Tests.Fakes;

namespace MTool.Tests.Diagnostics;

/// <summary>
/// The owner's own check in the "Send EC data" preview (plan asama16 16c): the values the report read, the two
/// questions, and schema 3's <c>ownerCheck</c> block. Only answers the user chose are sent; there is no free text.
/// </summary>
public sealed class OwnerCheckTests
{
    private static readonly SystemInfo System = new(
        "Micro-Star International Co., Ltd.", "GF63 Thin 10SC", "MS-16R5", "E16R5IMS.104", "2020-05-01", null, null);

    private static EcReadout Ec(params FieldReadout[] fields) => new(
        new FirmwareInfo("16R5EMS1.102", "01012020"),
        new DeviceMatch(MatchKind.None, null, null),
        "msi-wmi1-generic",
        TestLayouts.P65.Capabilities,
        new FieldScan(fields, 0));

    private static DeviceReportInput Input(
        WmiProbeOutcome? wmi = null,
        Section<EcReadout>? ec = null,
        Section<Wmi2Readout>? wmi2 = null,
        ExperimentalSession? experimental = null) => new(
            "0.18.0-beta.3",
            new DateTimeOffset(2026, 12, 7, 9, 30, 0, TimeSpan.Zero),
            Section.Ok(System),
            wmi ?? WmiProbeOutcome.Answered(WmiInterface.Wmi1),
            Section.Ok<IReadOnlyList<WmiClassInfo>>([]),
            MsiInfo.Unknown,
            Section.Ok(0),
            ec ?? Section.Ok(Ec(new FieldReadout(0x68, "MSI_CPU[1]", 51), new FieldReadout(0x80, "MSI_VGA[1]", 36))),
            wmi2,
            experimental);

    private static DeviceReportInput Empty() => Input(
        wmi: WmiProbeOutcome.Answered(null), ec: Section.Failed<EcReadout>("not read"));

    /// <summary>Get_Data answers at every pinned register; the tach bytes are a big-endian RPM.</summary>
    private static Wmi2Readout Wmi2Data(byte cpuTemp = 55, byte gpuTemp = 0)
    {
        var values = new Dictionary<byte, byte>
        {
            [0x68] = cpuTemp,
            [0x80] = gpuTemp,
            [0x71] = 40,
            [0x89] = 0,
            [0xC8] = 0x00,
            [0xC9] = 0xA0,
            [0xCA] = 0x00,
            [0xCB] = 0x00,
            [0x98] = 0x02,
            [0xD2] = 0xC1,
            [0xD4] = 0x0D,
            [0xD7] = 0xE4,
        };
        var calls = Wmi2Calls.DataRegisters.Select(register =>
        {
            var packet = new byte[Wmi2Probe.PacketLength];
            (packet[0], packet[1]) = (Wmi2Probe.Success, values[register]);
            return new Wmi2Call(Wmi2Calls.GetData, register, packet, null);
        });
        return new Wmi2Readout(calls.ToList());
    }

    private static JsonElement Root(string json) => JsonDocument.Parse(json).RootElement;

    // ---- ReportSensors ----

    [Fact]
    public void A_WMI1_report_gives_both_temperatures_and_no_RPM()
    {
        ReportSensors.From(Input()).Should().Be(new ReportSensors(51, 36, null, null));
    }

    [Fact]
    public void A_sleeping_GPU_has_no_temperature()
    {
        var input = Input(ec: Section.Ok(Ec(new FieldReadout(0x68, "MSI_CPU[1]", 38), new FieldReadout(0x80, "MSI_VGA[1]", 0))));

        ReportSensors.From(input).Should().Be(new ReportSensors(38, null, null, null));
    }

    [Fact]
    public void A_field_that_could_not_be_read_has_no_value()
    {
        var input = Input(ec: Section.Ok(Ec(new FieldReadout(0x68, "MSI_CPU[1]", null), new FieldReadout(0x80, "MSI_VGA[1]", 40))));

        ReportSensors.From(input).Should().Be(new ReportSensors(null, 40, null, null));
    }

    [Fact]
    public void No_temperature_at_all_means_nothing_to_compare()
    {
        var input = Input(ec: Section.Ok(Ec(new FieldReadout(0xF2, "MSI_System[7]", 0xC4))));

        ReportSensors.From(input).Should().BeNull();
    }

    [Fact]
    public void A_WMI2_report_gives_temperatures_and_a_clear_RPM()
    {
        var input = Input(wmi: WmiProbeOutcome.Answered(WmiInterface.Wmi2), ec: Section.Failed<EcReadout>("not read"), wmi2: Section.Ok(Wmi2Data()));

        ReportSensors.From(input).Should().Be(new ReportSensors(55, null, RpmCodec.ToRpm(0, 0xA0), 0));
    }

    [Fact]
    public void A_WMI2_report_with_a_register_missing_has_nothing_to_compare()
    {
        var calls = Wmi2Data().Calls.Where(c => c.Sub != 0x80).ToList();
        var input = Input(wmi: WmiProbeOutcome.Answered(WmiInterface.Wmi2), ec: Section.Failed<EcReadout>("not read"), wmi2: Section.Ok(new Wmi2Readout(calls)));

        ReportSensors.From(input).Should().BeNull();
    }

    [Fact]
    public void A_report_with_no_interface_has_nothing_to_compare()
    {
        ReportSensors.From(Empty()).Should().BeNull();
    }

    // ---- EcSubmission ----

    [Fact]
    public void The_schema_is_version_3()
    {
        Root(EcSubmission.ToJson(Input(), [])).GetProperty("schemaVersion").GetInt32().Should().Be(3);
    }

    [Fact]
    public void Without_answers_there_is_no_ownerCheck_block()
    {
        Root(EcSubmission.ToJson(Input(), [])).TryGetProperty("ownerCheck", out _).Should().BeFalse();
        Root(EcSubmission.ToJson(Input(), [], new OwnerCheck())).TryGetProperty("ownerCheck", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(OwnerSensorsAnswer.Matches, "matches")]
    [InlineData(OwnerSensorsAnswer.Differs, "differs")]
    [InlineData(OwnerSensorsAnswer.NotChecked, "not_checked")]
    public void A_sensors_answer_alone_is_sent_alone(OwnerSensorsAnswer answer, string word)
    {
        var block = Root(EcSubmission.ToJson(Input(), [], new OwnerCheck(Sensors: answer))).GetProperty("ownerCheck");

        block.GetProperty("sensors").GetString().Should().Be(word);
        block.TryGetProperty("performanceMode", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(OwnerModeAnswer.Extreme, "extreme")]
    [InlineData(OwnerModeAnswer.Balanced, "balanced")]
    [InlineData(OwnerModeAnswer.Silent, "silent")]
    [InlineData(OwnerModeAnswer.SuperBattery, "super_battery")]
    [InlineData(OwnerModeAnswer.Other, "other")]
    [InlineData(OwnerModeAnswer.Unknown, "unknown")]
    public void A_mode_answer_alone_is_sent_alone(OwnerModeAnswer answer, string word)
    {
        var block = Root(EcSubmission.ToJson(Input(), [], new OwnerCheck(PerformanceMode: answer))).GetProperty("ownerCheck");

        block.GetProperty("performanceMode").GetString().Should().Be(word);
        block.TryGetProperty("sensors", out _).Should().BeFalse();
    }

    [Fact]
    public void The_block_comes_last()
    {
        var json = EcSubmission.ToJson(Input(), [], new OwnerCheck(OwnerSensorsAnswer.Matches, OwnerModeAnswer.Balanced));

        Root(json).EnumerateObject().Last().Name.Should().Be("ownerCheck");
    }

    // ---- SubmissionDraft ----

    [Fact]
    public void A_report_with_no_interface_and_nothing_read_has_no_data()
    {
        new SubmissionDraft(Empty(), []).HasData.Should().BeFalse();
    }

    [Fact]
    public void A_probe_that_failed_still_has_something_to_send()
    {
        var input = Empty() with { Interface = WmiProbeOutcome.Failed(new WmiFailure(WmiProbeStage.Connect, 0x8004100C)) };

        new SubmissionDraft(input, []).HasData.Should().BeTrue();
    }

    [Fact]
    public void A_WMI1_report_has_data_and_asks_the_owner()
    {
        var draft = new SubmissionDraft(Input(), []);

        draft.HasData.Should().BeTrue();
        draft.AsksOwner.Should().BeTrue();
        draft.Sensors.Should().Be(new ReportSensors(51, 36, null, null));
    }

    [Fact]
    public void A_report_with_nothing_to_compare_asks_the_owner_nothing()
    {
        var input = Input(ec: Section.Ok(Ec(new FieldReadout(0xF2, "MSI_System[7]", 0xC4))));
        var draft = new SubmissionDraft(input, []);

        draft.AsksOwner.Should().BeFalse();
        draft.Render([], new OwnerCheck(OwnerSensorsAnswer.Matches)).Should().Be(EcSubmission.ToJson(input, []));
    }

    [Fact]
    public void The_owner_answers_are_rendered_into_the_text()
    {
        var draft = new SubmissionDraft(Input(), []);
        var owner = new OwnerCheck(OwnerSensorsAnswer.Differs, OwnerModeAnswer.Silent);

        draft.Render([], owner).Should().Be(EcSubmission.ToJson(Input(), [], owner));
    }

    [Fact]
    public void Render_without_owner_answers_is_the_plain_payload()
    {
        new SubmissionDraft(Input(), []).Render([]).Should().Be(EcSubmission.ToJson(Input(), []));
    }

    /// <summary>The same bytes the M-Tool-reports Worker pins as its v3 contract.</summary>
    [Fact]
    public void The_payload_with_answers_is_byte_for_byte_the_v3_contract_sample()
    {
        var sample = File.ReadAllText(Path.Combine(RepoFiles.Root, "tests", "MTool.Tests", "Contracts", "ec-submission-v3-owner.sample.json"));

        EcSubmissionTests.SampleJson(new OwnerCheck(OwnerSensorsAnswer.Matches, OwnerModeAnswer.Balanced))
            .Should().Be(sample.ReplaceLineEndings("\n").TrimEnd('\n'));
    }
}
