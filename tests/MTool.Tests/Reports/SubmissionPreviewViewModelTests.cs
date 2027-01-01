using MTool.App.Resources;
using MTool.App.ViewModels;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Diagnostics;
using MTool.Core.Ec;
using MTool.Tests.Fakes;

namespace MTool.Tests.Reports;

/// <summary>
/// The "Send EC data" preview (plan asama15 15c-6): one "worked / did not work / did not try" question per switch a
/// write changed, the text rendered again on every answer, and the text shown last is the text sent.
/// </summary>
public sealed class SubmissionPreviewViewModelTests
{
    private static DeviceReportInput Input(ExperimentalSession? experimental) => new(
        "0.18.0-beta.1",
        new DateTimeOffset(2026, 11, 14, 9, 30, 0, TimeSpan.Zero),
        Section.Ok(new SystemInfo("Micro-Star International Co., Ltd.", "Katana GF66 11UE", null, null, null, null, null)),
        WmiProbeOutcome.Answered(WmiInterface.Wmi2),
        Section.Ok<IReadOnlyList<WmiClassInfo>>([]),
        MsiInfo.Unknown,
        Section.Ok(0),
        Section.Failed<EcReadout>("not read"),
        Experimental: experimental);

    private static SubmissionDraft Draft(params ExperimentalWriteRecord[] writes) => new(
        Input(writes.Length == 0 ? null : new ExperimentalSession("15M3EMS1.109", ExperimentalLayout.Of(Wmi2LayoutCheck.Check(new Wmi2Status(0x02, 0xC1, 0x0D, 0xE4))), writes, [])), []);

    private static SubmissionDraft TwoSwitches() => Draft(
        new ExperimentalWriteRecord(ExperimentalFeature.CoolerBoost, 0x02, 0x82, EcReadBack.Ok),
        new ExperimentalWriteRecord(ExperimentalFeature.ChargeLimit, 0xE4, 0xD0, EcReadBack.Ok));

    [Fact]
    public void Without_experimental_writes_there_are_no_questions_and_the_text_is_the_payload()
    {
        var draft = Draft();

        var preview = new SubmissionPreviewViewModel(draft);

        preview.Questions.Should().BeEmpty();
        preview.HasQuestions.Should().BeFalse();
        preview.Text.Should().Be(draft.Render([]));
    }

    [Fact]
    public void One_question_per_changed_switch_named_as_in_the_WMI2_window_and_none_answered()
    {
        var preview = new SubmissionPreviewViewModel(TwoSwitches());

        preview.HasQuestions.Should().BeTrue();
        preview.Questions.Select(q => q.Feature).Should().Equal(ExperimentalFeature.CoolerBoost, ExperimentalFeature.ChargeLimit);
        preview.Questions.Select(q => q.Label).Should().Equal(Strings.Wmi2_CoolerBoost, Strings.Wmi2_ChargeLimit);
        preview.Questions.Should().OnlyContain(q => q.Answer == null);
    }

    [Fact]
    public void Each_answer_renders_the_text_again_with_it()
    {
        var draft = TwoSwitches();
        var preview = new SubmissionPreviewViewModel(draft);
        var changes = new List<string?>();
        preview.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        preview.Questions[1].ChooseCommand.Execute(ExperimentalAnswer.NotTried);
        preview.Questions[0].ChooseCommand.Execute(ExperimentalAnswer.Worked);

        preview.Questions[0].Answer.Should().Be(ExperimentalAnswer.Worked);
        preview.Text.Should().Be(draft.Render([
            new ExperimentalFeedback(ExperimentalFeature.CoolerBoost, ExperimentalAnswer.Worked),
            new ExperimentalFeedback(ExperimentalFeature.ChargeLimit, ExperimentalAnswer.NotTried),
        ]));
        preview.Text.Should().Contain("\"user\": \"worked\"");
        changes.Should().Contain(nameof(SubmissionPreviewViewModel.Text));
    }

    [Fact]
    public void Changing_an_answer_replaces_it()
    {
        var draft = TwoSwitches();
        var preview = new SubmissionPreviewViewModel(draft);

        preview.Questions[0].ChooseCommand.Execute(ExperimentalAnswer.Worked);
        preview.Questions[0].ChooseCommand.Execute(ExperimentalAnswer.NotWorked);

        preview.Text.Should().Be(draft.Render([new ExperimentalFeedback(ExperimentalFeature.CoolerBoost, ExperimentalAnswer.NotWorked)]));
    }

    // ---- The owner's check (plan asama16 16c) ----

    private static SubmissionDraft Wmi1Draft(byte cpu = 51, byte gpu = 36) => new(new DeviceReportInput(
        "0.18.0-beta.3",
        new DateTimeOffset(2026, 12, 7, 9, 30, 0, TimeSpan.Zero),
        Section.Ok(new SystemInfo("Micro-Star International Co., Ltd.", "GF63 Thin 10SC", null, null, null, null, null)),
        WmiProbeOutcome.Answered(WmiInterface.Wmi1),
        Section.Ok<IReadOnlyList<WmiClassInfo>>([]),
        MsiInfo.Unknown,
        Section.Ok(0),
        Section.Ok(new EcReadout(null, new DeviceMatch(MatchKind.None, null, null), "msi-wmi1-generic", TestLayouts.P65.Capabilities,
            new FieldScan([new FieldReadout(0x68, "MSI_CPU[1]", cpu), new FieldReadout(0x80, "MSI_VGA[1]", gpu)], 0)))), []);

    [Fact]
    public void A_report_with_temperatures_asks_the_owner_and_nothing_is_chosen()
    {
        var preview = new SubmissionPreviewViewModel(Wmi1Draft());

        preview.HasOwnerQuestions.Should().BeTrue();
        preview.SensorsAnswer.Should().BeNull();
        preview.ModeAnswer.Should().BeNull();
        preview.Text.Should().NotContain("ownerCheck");
    }

    [Fact]
    public void A_report_without_temperatures_asks_the_owner_nothing()
    {
        new SubmissionPreviewViewModel(Draft()).HasOwnerQuestions.Should().BeFalse();
    }

    [Fact]
    public void The_values_line_names_both_temperatures()
    {
        var line = new SubmissionPreviewViewModel(Wmi1Draft()).ValuesLine;

        line.Should().Be(string.Format(Strings.Submit_OwnerValues, "CPU 51 °C · GPU 36 °C"));
    }

    [Fact]
    public void A_temperature_that_was_not_read_is_a_dash()
    {
        var line = new SubmissionPreviewViewModel(Wmi1Draft(gpu: 0)).ValuesLine;

        line.Should().Be(string.Format(Strings.Submit_OwnerValues, "CPU 51 °C · GPU —"));
    }

    [Fact]
    public void Fan_speeds_are_named_when_the_report_has_them()
    {
        ValuesText(new ReportSensors(55, null, 2987, 0))
            .Should().Be($"CPU 55 °C · GPU — · CPU {Strings.Submit_OwnerFan} 2987 RPM · GPU {Strings.Submit_OwnerFan} 0 RPM");
    }

    [Fact]
    public void An_unclear_fan_speed_is_a_dash()
    {
        ValuesText(new ReportSensors(55, 40, null, 1200))
            .Should().Be($"CPU 55 °C · GPU 40 °C · CPU {Strings.Submit_OwnerFan} — · GPU {Strings.Submit_OwnerFan} 1200 RPM");
    }

    private static string ValuesText(ReportSensors sensors) => SubmissionPreviewViewModel.ValuesText(sensors);

    [Fact]
    public void The_owner_answers_render_the_text_again()
    {
        var draft = Wmi1Draft();
        var preview = new SubmissionPreviewViewModel(draft);
        var changes = new List<string?>();
        preview.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        preview.ChooseSensorsCommand.Execute(OwnerSensorsAnswer.Matches);
        preview.ChooseModeCommand.Execute(OwnerModeAnswer.Balanced);

        preview.SensorsAnswer.Should().Be(OwnerSensorsAnswer.Matches);
        preview.ModeAnswer.Should().Be(OwnerModeAnswer.Balanced);
        preview.Text.Should().Be(draft.Render([], new OwnerCheck(OwnerSensorsAnswer.Matches, OwnerModeAnswer.Balanced)));
        changes.Should().Contain(nameof(SubmissionPreviewViewModel.Text));
    }

    [Fact]
    public void One_owner_answer_sends_only_that_answer()
    {
        var draft = Wmi1Draft();
        var preview = new SubmissionPreviewViewModel(draft);

        preview.ChooseModeCommand.Execute(OwnerModeAnswer.Unknown);
        preview.ChooseModeCommand.Execute(OwnerModeAnswer.Silent);

        preview.Text.Should().Be(draft.Render([], new OwnerCheck(PerformanceMode: OwnerModeAnswer.Silent)));
    }

    [Fact]
    public void The_owner_questions_have_their_own_words()
    {
        new[]
        {
            Strings.Submit_OwnerIntro, Strings.Submit_OwnerSensorsQuestion, Strings.Submit_OwnerMatches, Strings.Submit_OwnerDiffers,
            Strings.Submit_OwnerModeQuestion, Strings.Submit_ModeExtreme, Strings.Submit_ModeBalanced, Strings.Submit_ModeSilent,
            Strings.Submit_ModeSuperBattery, Strings.Submit_ModeOther, Strings.Submit_ModeUnknown, Strings.Submit_NoData,
        }.Should().OnlyHaveUniqueItems().And.NotContain(s => string.IsNullOrWhiteSpace(s));
    }

    [Fact]
    public void The_three_answers_have_their_own_words()
    {
        new[] { Strings.Submit_FeedbackWorked, Strings.Submit_FeedbackNotWorked, Strings.Submit_FeedbackNotTried, Strings.Submit_FeedbackIntro }
            .Should().OnlyHaveUniqueItems().And.NotContain(s => string.IsNullOrWhiteSpace(s));
    }
}
