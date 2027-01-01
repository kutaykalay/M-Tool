using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MTool.App.Resources;
using MTool.Core.Diagnostics;

namespace MTool.App.ViewModels;

/// <summary>
/// The "Send EC data" preview (plan asama15 15c-6). After an experimental write it asks, once per switch a write
/// changed, whether the switch worked; nothing is chosen until the user chooses, and an unanswered question sends
/// nothing. Every answer renders <see cref="Text"/> again, and the window sends exactly <see cref="Text"/>, so the
/// bytes sent are the bytes shown. When the report read temperatures it also shows them and asks the owner two
/// questions (plan asama16 16c): do HWiNFO or MSI Center show about the same, and which performance mode is on.
/// </summary>
internal sealed partial class SubmissionPreviewViewModel : ObservableObject
{
    private readonly SubmissionDraft _draft;

    public SubmissionPreviewViewModel(SubmissionDraft draft)
    {
        _draft = draft ?? throw new ArgumentNullException(nameof(draft));
        Questions = draft.Questions.Select(f => new SubmissionQuestion(f, LabelOf(f), Render)).ToList().AsReadOnly();
        ValuesLine = draft.Sensors is { } sensors ? string.Format(CultureInfo.CurrentCulture, Strings.Submit_OwnerValues, ValuesText(sensors)) : "";
        Text = draft.Render([]);
    }

    /// <summary>True when the report read a temperature, so the owner has something to compare.</summary>
    public bool HasOwnerQuestions => _draft.AsksOwner;

    /// <summary>The values the owner is asked to compare; empty when nothing is asked.</summary>
    public string ValuesLine { get; }

    /// <summary>Null until the user chooses.</summary>
    [ObservableProperty]
    public partial OwnerSensorsAnswer? SensorsAnswer { get; private set; }

    /// <summary>Null until the user chooses.</summary>
    [ObservableProperty]
    public partial OwnerModeAnswer? ModeAnswer { get; private set; }

    /// <summary>"CPU 51 °C · GPU 36 °C", then the fans when the report has them; a value not read is a dash.</summary>
    internal static string ValuesText(ReportSensors sensors)
    {
        var parts = new List<string> { $"CPU {Celsius(sensors.CpuTempC)}", $"GPU {Celsius(sensors.GpuTempC)}" };
        if (sensors.CpuRpm is not null || sensors.GpuRpm is not null)
        {
            parts.Add($"CPU {Strings.Submit_OwnerFan} {Rpm(sensors.CpuRpm)}");
            parts.Add($"GPU {Strings.Submit_OwnerFan} {Rpm(sensors.GpuRpm)}");
        }

        return string.Join(" · ", parts);
    }

    private const string NoValue = "—";

    private static string Celsius(int? value) => value is { } c ? c.ToString(CultureInfo.InvariantCulture) + " °C" : NoValue;

    private static string Rpm(int? value) => value is { } rpm ? rpm.ToString(CultureInfo.InvariantCulture) + " RPM" : NoValue;

    [RelayCommand]
    private void ChooseSensors(OwnerSensorsAnswer answer)
    {
        SensorsAnswer = answer;
        Render();
    }

    [RelayCommand]
    private void ChooseMode(OwnerModeAnswer answer)
    {
        ModeAnswer = answer;
        Render();
    }

    public IReadOnlyList<SubmissionQuestion> Questions { get; }

    public bool HasQuestions => Questions.Count > 0;

    /// <summary>The text shown, and the text sent on Send.</summary>
    [ObservableProperty]
    public partial string Text { get; private set; }

    private void Render() =>
        Text = _draft.Render(
            Questions
                .Where(q => q.Answer is not null)
                .Select(q => new ExperimentalFeedback(q.Feature, q.Answer!.Value))
                .ToList(),
            new OwnerCheck(SensorsAnswer, ModeAnswer));

    /// <summary>The names the windows use for their switches.</summary>
    private static string LabelOf(ExperimentalFeature feature) => feature switch
    {
        ExperimentalFeature.CoolerBoost => Strings.Wmi2_CoolerBoost,
        ExperimentalFeature.PerformanceMode => Strings.Wmi2_PerformanceMode,
        ExperimentalFeature.ChargeLimit => Strings.Wmi2_ChargeLimit,
        ExperimentalFeature.FanSpeeds => Strings.Wmi2_FanSpeeds,
        _ => Strings.Wmi2_FanMode,
    };
}

/// <summary>One switch's question in the preview.</summary>
internal sealed partial class SubmissionQuestion(ExperimentalFeature feature, string label, Action answered) : ObservableObject
{
    public ExperimentalFeature Feature { get; } = feature;

    public string Label { get; } = label;

    /// <summary>Null until the user chooses.</summary>
    [ObservableProperty]
    public partial ExperimentalAnswer? Answer { get; private set; }

    [RelayCommand]
    private void Choose(ExperimentalAnswer answer)
    {
        Answer = answer;
        answered();
    }
}
