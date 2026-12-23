namespace Overshoot.Core.Logs;

public enum Axis { Roll = 0, Pitch = 1, Yaw = 2 }

/// <summary>The names Betaflight gives to the fields we use, all in one place.</summary>
public static class FlightFields
{
    public static string Setpoint(Axis axis) => $"setpoint[{(int)axis}]";
    public static string Gyro(Axis axis) => $"gyroADC[{(int)axis}]";
    public static string GyroUnfiltered(Axis axis) => $"gyroUnfilt[{(int)axis}]";
    public static string P(Axis axis) => $"axisP[{(int)axis}]";
    public static string I(Axis axis) => $"axisI[{(int)axis}]";
    public static string D(Axis axis) => $"axisD[{(int)axis}]";
    public static string F(Axis axis) => $"axisF[{(int)axis}]";
    public static string Motor(int index) => $"motor[{index}]";

    public const string ThrottleSetpoint = "setpoint[3]";
    public const string ThrottleCommand = "rcCommand[3]";

    /// <summary>
    /// The gyro before all filters. Older logs have no own field for it, but contain it in the debug
    /// fields if they were recorded with debug_mode GYRO_SCALED (6).
    /// </summary>
    public static float[]? GyroUnfilteredValues(FlightLog log, Axis axis) =>
        log.Get(GyroUnfiltered(axis)) ?? (log.Settings.GetNumber("debug_mode") == 6 ? log.Get($"debug[{(int)axis}]") : null);

    /// <summary>
    /// Throttle in percent, or null if the log has no throttle.
    /// setpoint[3] runs from 0 to 1000. Older logs only have rcCommand[3], from 1000 to 2000.
    /// </summary>
    public static float[]? ThrottlePercent(FlightLog log)
    {
        if (log.Get(ThrottleSetpoint) is { } setpoint)
            return Array.ConvertAll(setpoint, value => value / 10f);
        if (log.Get(ThrottleCommand) is { } command)
            return Array.ConvertAll(command, value => (value - 1000f) / 10f);
        return null;
    }
}
