using System.Globalization;
using System.Text;
using Overshoot.Core.Logs;

namespace Overshoot.Core.Simulation;

/// <summary>PID values of one axis. D2 is the second D value (d_min or d_max, depending on the version).</summary>
public sealed record AxisPid(Axis Axis, double P, double I, double D, double? D2, double? F);

/// <summary>Factors, 1 = unchanged.</summary>
public sealed record PidFactors(double Master = 1, double PI = 1, double I = 1, double D = 1, double F = 1, double Pitch = 1);

/// <summary>Multiplies all PIDs together, so their balance stays the same, and writes them as Betaflight commands.</summary>
public static class PidSliders
{
    private const int Highest = 250, HighestF = 1000;

    /// <summary>Reads the PIDs from a log. Axes that the log does not contain are left out.</summary>
    public static IReadOnlyList<AxisPid> FromLog(LogSettings log)
    {
        double[] second = log.GetNumbers(SecondD(log) ?? "");
        double[] forward = log.GetNumbers("ff_weight") is { Length: 3 } weights ? weights : log.GetNumbers("feedforward_weight");
        var result = new List<AxisPid>();
        foreach (Axis axis in Enum.GetValues<Axis>())
        {
            if (log.GetNumbers($"{axis}PID") is [var p, var i, var d])
            {
                result.Add(new AxisPid(axis, p, i, d,
                    second.Length == 3 && second[(int)axis] > 0 ? second[(int)axis] : null,
                    forward.Length == 3 ? forward[(int)axis] : null));
            }
        }
        return result;
    }

    /// <summary>Name of the setting with the second D value, or null.</summary>
    private static string? SecondD(LogSettings log) => log.Get("d_min") is not null ? "d_min" : log.Get("d_max") is not null ? "d_max" : null;

    public static AxisPid Apply(AxisPid pid, PidFactors factors)
    {
        double all = factors.Master * (pid.Axis == Axis.Pitch ? factors.Pitch : 1);
        static double Round(double value, int highest) => Math.Clamp(Math.Round(value), 0, highest);
        return pid with
        {
            P = Round(pid.P * all * factors.PI, Highest),
            I = Round(pid.I * all * factors.PI * factors.I, Highest),
            D = Round(pid.D * all * factors.D, Highest),
            D2 = pid.D2 is { } d2 ? Round(d2 * all * factors.D, Highest) : null,
            F = pid.F is { } f ? Round(f * all * factors.F, HighestF) : null,
        };
    }

    /// <summary>Commands for the CLI tab of the Betaflight configurator.</summary>
    public static string ToCommands(IEnumerable<AxisPid> pids, LogSettings log)
    {
        var text = new StringBuilder();
        void Set(string name, double value) => text.Append(CultureInfo.InvariantCulture, $"set {name} = {value}\n");
        // Otherwise Betaflight's own sliders would overwrite the values again.
        if (log.Get("simplified_pids_mode") is not null)
            text.Append("set simplified_pids_mode = OFF\n");
        foreach (AxisPid pid in pids)
        {
            string axis = pid.Axis.ToString().ToLowerInvariant();
            Set($"p_{axis}", pid.P);
            Set($"i_{axis}", pid.I);
            Set($"d_{axis}", pid.D);
            if (pid.D2 is { } d2 && SecondD(log) is { } name)
                Set($"{name}_{axis}", d2);
            if (pid.F is { } f)
                Set($"f_{axis}", f);
        }
        return text.Append("save\n").ToString();
    }
}
