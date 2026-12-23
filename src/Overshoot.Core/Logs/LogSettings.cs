using System.Globalization;

namespace Overshoot.Core.Logs;

public enum SettingGroup { Pid, Filter, Logging, Other }

/// <summary>
/// The settings from the log header, for example "rollPID" = "45,80,40".
/// Nothing is guessed: a setting that is not in the file is reported as missing (null).
/// </summary>
public sealed class LogSettings
{
    /// <summary>Marks logs made by <see cref="Demo.SyntheticLog"/>.</summary>
    public const string SyntheticKey = "overshoot_synthetic";

    /// <summary>Marks files written by Overshoot, whose values already have the usual units.</summary>
    public const string UsualUnitsKey = "overshoot_usual_units";

    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = [];

    public int Count => _values.Count;

    /// <summary>All settings in the order of the file.</summary>
    public IEnumerable<KeyValuePair<string, string>> All =>
        _order.Select(key => KeyValuePair.Create(key, _values[key]));

    public void Set(string key, string value)
    {
        if (!_values.ContainsKey(key))
            _order.Add(key);
        _values[key] = value;
    }

    public string? Get(string key) => _values.GetValueOrDefault(key);

    /// <summary>Reads a setting as a number. Returns null if it is missing or not a number.</summary>
    public double? GetNumber(string key) =>
        double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? number
            : null;

    /// <summary>Reads a list like "45,80,40". Returns an empty list if it is missing or contains something else.</summary>
    public double[] GetNumbers(string key)
    {
        string[] parts = (Get(key) ?? "").Split(',');
        var numbers = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]))
                return [];
        }
        return numbers;
    }

    /// <summary>
    /// How many samples per second should be in the log according to the settings,
    /// or null if the file does not say so.
    /// "looptime" is the time of one gyro loop in microseconds, "pid_process_denom" says how many
    /// gyro loops make one PID loop, and "P interval" says every how many PID loops are logged.
    /// </summary>
    public double? ExpectedSampleRate
    {
        get
        {
            double? looptime = GetNumber("looptime");
            double? pidDivider = GetNumber("pid_process_denom");
            double? interval = ReadInterval(Get("P interval"));
            if (looptime is not > 0 || pidDivider is not > 0 || interval is not > 0)
                return null;
            return 1_000_000 / (looptime.Value * pidDivider.Value * interval.Value);
        }
    }

    /// <summary>
    /// The gyro_scale setting. Betaflight writes it as the bits of a float, for example
    /// 0x3f800000 = 1.0. With 1.0 the gyro values are already degrees per second.
    /// </summary>
    public double? GyroScale
    {
        get
        {
            string? text = Get("gyro_scale");
            if (text is null)
                return null;
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint bits)
                    ? BitConverter.UInt32BitsToSingle(bits)
                    : null;
            }
            return GetNumber("gyro_scale");
        }
    }

    /// <summary>Sorts a setting into a group, only to make the list in the app easier to read.</summary>
    public static SettingGroup GroupOf(string key)
    {
        string k = key.ToLowerInvariant();

        if (ContainsAny(k, "lowpass", "lpf", "notch", "rpm_filter", "filter_type", "dterm_filter", "smoothing"))
            return SettingGroup.Filter;
        if (k.EndsWith("pid") || k.StartsWith("ff_")
            || ContainsAny(k, "d_min", "d_max", "feedforward", "iterm", "tpa_", "anti_gravity", "pidsum", "simplified_"))
            return SettingGroup.Pid;
        if (k is "looptime" or "pid_process_denom" or "gyro_sync_denom" or "i interval" or "p interval" or "p ratio"
            || ContainsAny(k, "debug_mode", "blackbox", "firmware", "craft", "board"))
            return SettingGroup.Logging;
        return SettingGroup.Other;
    }

    private static bool ContainsAny(string text, params ReadOnlySpan<string> parts)
    {
        foreach (string part in parts)
        {
            if (text.Contains(part))
                return true;
        }
        return false;
    }

    /// <summary>"P interval" is either a number ("2") or, in older logs, a fraction ("1/2" = every 2nd).</summary>
    private static double? ReadInterval(string? text)
    {
        if (text is null)
            return null;
        string[] parts = text.Split('/');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double first))
            return null;
        if (parts.Length == 1)
            return first;
        return parts.Length == 2
               && first > 0
               && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double second)
            ? second / first
            : null;
    }
}
