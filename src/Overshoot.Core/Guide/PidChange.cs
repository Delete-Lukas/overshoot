using System.Globalization;
using System.Text;
using Overshoot.Core.Logs;
using Overshoot.Core.Simulation;

namespace Overshoot.Core.Guide;

/// <summary>Commands for the CLI tab of the Betaflight configurator, and the commands that take them back.</summary>
public sealed record PidChange(string Commands, string Undo)
{
    /// <summary>
    /// Writes only the values that change. Returns null if nothing changes or if the log contains no PIDs,
    /// because a made-up starting value could be dangerous.
    /// </summary>
    public static PidChange? Create(LogSettings log, Func<AxisPid, AxisPid> change)
    {
        var commands = new StringBuilder();
        var undo = new StringBuilder();
        foreach (AxisPid before in PidSliders.FromLog(log))
        {
            AxisPid after = change(before);
            string axis = before.Axis.ToString().ToLowerInvariant();
            void Write(string name, double? from, double? to)
            {
                if (from is not { } old || to is not { } next || old == next)
                    return;
                commands.Append(CultureInfo.InvariantCulture, $"set {name}_{axis} = {next}\n");
                undo.Append(CultureInfo.InvariantCulture, $"set {name}_{axis} = {old}\n");
            }
            Write("p", before.P, after.P);
            Write("i", before.I, after.I);
            Write("d", before.D, after.D);
            Write(PidSliders.SecondD(log) ?? "", before.D2, after.D2);
            Write("f", before.F, after.F);
        }
        if (commands.Length == 0)
            return null;

        // While Betaflight's own sliders are on, they would overwrite single values again.
        string? sliders = SliderMode(log);
        if (log.Get(SliderSetting) is not null && sliders != "OFF")
        {
            commands.Insert(0, $"set {SliderSetting} = OFF\n");
            if (sliders is not null)
                undo.Append($"set {SliderSetting} = {sliders}\n");
        }
        return new PidChange(commands.Append("save\n").ToString(), undo.Append("save\n").ToString());
    }

    private const string SliderSetting = "simplified_pids_mode";

    /// <summary>The log contains a number, the command needs a name.</summary>
    private static string? SliderMode(LogSettings log) => log.Get(SliderSetting)?.ToUpperInvariant() switch
    {
        "0" or "OFF" => "OFF",
        "1" or "RP" => "RP",
        "2" or "RPY" => "RPY",
        _ => null,
    };
}
