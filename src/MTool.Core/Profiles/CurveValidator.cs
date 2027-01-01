using System.Globalization;
using MTool.Core.Ec;
using MTool.Core.Localization;
using MTool.Core.Resources;

namespace MTool.Core.Profiles;

/// <summary>Whole-curve rules every fan table must pass before it can reach the EC.</summary>
public static class CurveValidator
{
    public const int PointCount = 7;

    /// <summary>The last step must start at or below this temperature...</summary>
    public const int SafetyFloorMaxLastThresholdC = 90;

    /// <summary>...and run at least this fast.</summary>
    public const int SafetyFloorMinLastSpeedPercent = 80;

    /// <summary>The fan must leave its idle speed by this temperature...</summary>
    public const int MaxFirstStepThresholdC = 65;

    /// <summary>...and run at least <see cref="EnvelopeMinSpeedPercent"/> once the chip reaches this temperature.</summary>
    public const int EnvelopeTemperatureC = 75;

    public const int EnvelopeMinSpeedPercent = 50;

    /// <summary>Returns human-readable problems in the UI language; empty when the curve is valid.</summary>
    /// <param name="downOffsets">
    /// The EC's down offsets for this fan (one per step after the idle point). M-Tool never writes
    /// them, so they are the factory values: <see cref="Device.FactoryDefaults.CpuDownOffsets"/>.
    /// </param>
    /// <param name="culture">The language of the problems; the UI language when null. The rules and their order do not depend on it.</param>
    /// <exception cref="ArgumentException">The offset count does not match a seven-point curve.</exception>
    public static IReadOnlyList<string> Validate(FanCurve curve, IReadOnlyList<int> downOffsets, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var points = curve.Points;
        if (points.Count != PointCount)
        {
            return [CoreText.Get(nameof(CoreStrings.Curve_PointCount), culture, PointCount, points.Count)];
        }

        var errors = new List<string>();
        if (points[0].UpThresholdC != 0)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_FirstPointThreshold), culture));
        }

        var downThresholds = curve.DownThresholdsC(downOffsets);
        for (var i = 0; i < PointCount; i++)
        {
            CheckSpeed(points, i, errors, culture);
            if (i > 0)
            {
                CheckThresholds(points, i, downThresholds[i - 1], errors, culture);
            }
        }

        CheckSafetyFloor(points[^1], errors, culture);
        CheckEnvelope(points, errors, culture);
        return errors.AsReadOnly();
    }

    /// <summary>
    /// The rules for a curve whose thresholds are the laptop's own and stay so (experimental fan speeds, plan
    /// asama17 §3): only what the user can change is judged. The speeds rise within 0-100 %, and the hot end is held
    /// at the same two temperatures as on the P65, wherever this laptop's steps start. Down offsets are unknown there.
    /// </summary>
    /// <param name="culture">The language of the problems; the UI language when null.</param>
    public static IReadOnlyList<string> ValidateSpeeds(FanCurve curve, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentUICulture;
        var points = curve.Points;
        if (points.Count != PointCount)
        {
            return [CoreText.Get(nameof(CoreStrings.Curve_PointCount), culture, PointCount, points.Count)];
        }

        var errors = new List<string>();
        for (var i = 0; i < PointCount; i++)
        {
            CheckSpeed(points, i, errors, culture);
        }

        CheckSpeedAt(points, EnvelopeTemperatureC, EnvelopeMinSpeedPercent, errors, culture);
        CheckSpeedAt(points, SafetyFloorMaxLastThresholdC, SafetyFloorMinLastSpeedPercent, errors, culture);
        return errors.AsReadOnly();
    }

    /// <summary>
    /// Whether every part of <paramref name="curves"/> is there. Curves from settings.json or a caller
    /// may have nulls the type does not show; check this before validating or comparing them.
    /// </summary>
    public static bool IsComplete(FanCurves? curves) =>
        curves?.Cpu?.Points is { } cpu && curves.Gpu?.Points is { } gpu
        && cpu.All(p => p is not null) && gpu.All(p => p is not null);

    /// <summary>
    /// Both fans of a profile with the factory down offsets M-Tool never changes, the same check the
    /// gateway makes. Problems start with "CPU: " or "GPU: "; empty when both curves are valid.
    /// </summary>
    /// <param name="culture">The language of the problems; the UI language when null.</param>
    public static IReadOnlyList<string> ValidateWithFactoryOffsets(FanCurves curves, CultureInfo? culture = null) =>
    [
        .. Validate(curves.Cpu, Device.FactoryDefaults.CpuDownOffsets, culture).Select(e => $"CPU: {e}"),
        .. Validate(curves.Gpu, Device.FactoryDefaults.GpuDownOffsets, culture).Select(e => $"GPU: {e}"),
    ];

    /// <summary>Stops curves that keep the fan idle or slow until the last step (e.g. 0 % up to 84 °C).</summary>
    private static void CheckEnvelope(IReadOnlyList<FanPoint> points, List<string> errors, CultureInfo culture)
    {
        if (points[1].UpThresholdC > MaxFirstStepThresholdC)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_EnvelopeFirstStep), culture, MaxFirstStepThresholdC));
        }

        CheckSpeedAt(points, EnvelopeTemperatureC, EnvelopeMinSpeedPercent, errors, culture);
    }

    private static void CheckSpeedAt(IReadOnlyList<FanPoint> points, int temperatureC, int minSpeedPercent, List<string> errors, CultureInfo culture)
    {
        // Below its first threshold the fan runs at the idle speed. A curve from settings.json may break
        // the idle-threshold rule too, so no point may be at or below this temperature; never throw.
        var speed = (points.LastOrDefault(p => p.UpThresholdC <= temperatureC) ?? points[0]).SpeedPercent;
        if (speed < minSpeedPercent)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_EnvelopeSpeed), culture, temperatureC, minSpeedPercent, speed));
        }
    }

    private static void CheckSpeed(IReadOnlyList<FanPoint> points, int i, List<string> errors, CultureInfo culture)
    {
        var speed = points[i].SpeedPercent;
        if (speed is < 0 or > EcWriteRules.MaxSpeedPercent)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_SpeedRange), culture, i + 1, EcWriteRules.MaxSpeedPercent));
        }

        if (i > 0 && speed < points[i - 1].SpeedPercent)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_SpeedDecreases), culture, i + 1));
        }
    }

    private static void CheckThresholds(IReadOnlyList<FanPoint> points, int i, int down, List<string> errors, CultureInfo culture)
    {
        var up = points[i].UpThresholdC;
        var previousUp = points[i - 1].UpThresholdC;

        if (up is < EcWriteRules.MinUpThresholdC or > EcWriteRules.MaxUpThresholdC)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_ThresholdRange), culture, i + 1, EcWriteRules.MinUpThresholdC, EcWriteRules.MaxUpThresholdC));
        }

        if (i > 1 && up <= previousUp)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_ThresholdOrder), culture, i + 1));
        }

        // The fixed factory offset decides the down threshold, so only the up threshold can fix this.
        if (down <= previousUp)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_DownThreshold), culture, i + 1, down, previousUp));
        }
    }

    private static void CheckSafetyFloor(FanPoint last, List<string> errors, CultureInfo culture)
    {
        if (last.UpThresholdC > SafetyFloorMaxLastThresholdC)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_LastStepStart), culture, SafetyFloorMaxLastThresholdC));
        }

        if (last.SpeedPercent < SafetyFloorMinLastSpeedPercent)
        {
            errors.Add(CoreText.Get(nameof(CoreStrings.Curve_LastStepSpeed), culture, SafetyFloorMinLastSpeedPercent));
        }
    }
}
