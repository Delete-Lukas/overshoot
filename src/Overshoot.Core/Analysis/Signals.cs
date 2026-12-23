using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>Everything that can be analysed separately for roll, pitch and yaw.</summary>
public enum Signal { GyroUnfiltered, Gyro, Setpoint, PidError, P, I, D, F, PidSum }

/// <summary>The numbers of a signal, or the names of the fields that are missing in the log.</summary>
public readonly record struct SignalData(float[]? Values, string Missing);

/// <summary>Reads signals from a log. Some are stored in the log, others are calculated from stored ones.</summary>
public static class Signals
{
    public static SignalData Read(FlightLog log, Signal signal, Axis axis)
    {
        switch (signal)
        {
            case Signal.GyroUnfiltered:
                return new(FlightFields.GyroUnfilteredValues(log, axis), FlightFields.GyroUnfiltered(axis));
            case Signal.PidError:
                string setpointName = FlightFields.Setpoint(axis), gyroName = FlightFields.Gyro(axis);
                return log.Get(setpointName) is { } setpoint && log.Get(gyroName) is { } gyro
                    ? new([.. setpoint.Zip(gyro, (wanted, real) => wanted - real)], "")
                    : new(null, $"{setpointName}, {gyroName}");
            case Signal.PidSum:
                float[]?[] terms = [log.Get(FlightFields.P(axis)), log.Get(FlightFields.I(axis)), log.Get(FlightFields.D(axis)), log.Get(FlightFields.F(axis))];
                if (terms[0] is null || terms[1] is null)
                    return new(null, $"{FlightFields.P(axis)}, {FlightFields.I(axis)}");
                var sum = new float[log.SampleCount];
                foreach (float[]? term in terms)
                {
                    for (int i = 0; term is not null && i < sum.Length; i++)
                        sum[i] += term[i];
                }
                return new(sum, "");
            default:
                string name = signal switch
                {
                    Signal.Gyro => FlightFields.Gyro(axis),
                    Signal.Setpoint => FlightFields.Setpoint(axis),
                    Signal.P => FlightFields.P(axis),
                    Signal.I => FlightFields.I(axis),
                    Signal.D => FlightFields.D(axis),
                    _ => FlightFields.F(axis),
                };
                return new(log.Get(name), name);
        }
    }

    /// <summary>First and last sample of a time range.</summary>
    public static (int First, int Last) Indexes(FlightLog log, (double Start, double End)? range) =>
        range is { } r ? (SampleTiming.IndexAt(log.Time, r.Start), SampleTiming.IndexAt(log.Time, r.End)) : (0, log.SampleCount - 1);

    /// <summary>
    /// How fast a motor turns, in turns per second (Hz). Needs RPM telemetry in the log and the number
    /// of magnets ("motor_poles") in the settings.
    /// </summary>
    public static float[]? MotorHz(FlightLog log, int motor)
    {
        if (log.Get($"eRPM[{motor}]") is not { } values || log.Settings.GetNumber("motor_poles") is not > 0)
            return null;
        // Logged is the electrical speed divided by 100. One mechanical turn has (magnets / 2) electrical turns.
        float factor = (float)(100 / 60.0 / (log.Settings.GetNumber("motor_poles")!.Value / 2));
        return Array.ConvertAll(values, value => value * factor);
    }

    /// <summary>
    /// Centre frequencies of the dynamic notches, if the log was recorded with debug_mode FFT_FREQ (17).
    /// Only fields that really stay between the smallest and largest allowed frequency are used.
    /// </summary>
    public static IReadOnlyList<float[]> DynamicNotchHz(FlightLog log)
    {
        if (log.Settings.GetNumber("debug_mode") != 17
            || log.Settings.GetNumber("dyn_notch_min_hz") is not { } low || log.Settings.GetNumber("dyn_notch_max_hz") is not { } high)
        {
            return [];
        }
        var found = new List<float[]>();
        for (int i = 0; i < 8; i++)
        {
            if (log.Get($"debug[{i}]") is not { } values)
                continue;
            int inside = values.Count(value => value >= low - 1 && value <= high + 1);
            if (inside > values.Length * 0.95)
                found.Add(values);
        }
        return found;
    }

    /// <summary>Battery voltage of the whole pack, or null.</summary>
    public static float[]? BatteryVolts(FlightLog log)
    {
        // Old versions store 0.1 V steps, newer ones 0.01 V. The largest cell voltage in the settings shows which.
        if (log.Get("vbatLatest") is not { } values || CellLimits(log) is not { } cell)
            return null;
        return Array.ConvertAll(values, value => (float)(value / cell.StepsPerVolt));
    }

    /// <summary>Battery level: 0 % = lowest cell voltage from the settings, 100 % = 4.2 V per cell.</summary>
    public static float[]? BatteryPercent(FlightLog log)
    {
        if (BatteryVolts(log) is not { } volts || CellLimits(log) is not { } cell || log.Settings.GetNumber("vbatref") is not > 0)
            return null;
        // "vbatref" is the voltage when the quad was armed.
        double cells = Math.Ceiling(log.Settings.GetNumber("vbatref")!.Value / cell.StepsPerVolt / cell.Highest);
        return Array.ConvertAll(volts, value => (float)((value / cells - cell.Lowest) / (4.2 - cell.Lowest) * 100));
    }

    private static (double Lowest, double Highest, double StepsPerVolt)? CellLimits(FlightLog log)
    {
        double[] limits = log.Settings.GetNumbers("vbatcellvoltage");
        if (limits.Length != 3 || limits[0] <= 0 || limits[2] <= limits[0])
            return null;
        double steps = limits[2] > 100 ? 100 : 10;
        return (limits[0] / steps, limits[2] / steps, steps);
    }

    /// <summary>
    /// The stick position converted to degrees per second with the rates from the log.
    /// Null for rates types other than "Betaflight" (0) and "Actual" (3).
    /// </summary>
    public static float[]? StickRate(FlightLog log, Axis axis)
    {
        int a = (int)axis;
        double[] rcRates = log.Settings.GetNumbers("rc_rates"), expos = log.Settings.GetNumbers("rc_expo"), rates = log.Settings.GetNumbers("rates");
        if (log.Get($"rcCommand[{a}]") is not { } command || rcRates.Length != 3 || expos.Length != 3 || rates.Length != 3)
            return null;
        double expo = expos[a] / 100;

        Func<double, double>? convert = log.Settings.GetNumber("rates_type") switch
        {
            0 => stick =>
            {
                double curved = stick * Math.Pow(Math.Abs(stick), 3) * expo + stick * (1 - expo);
                double rcRate = rcRates[a] / 100;
                if (rcRate > 2)
                    rcRate += 14.54 * (rcRate - 2);
                return 200 * rcRate * curved / Math.Clamp(1 - Math.Abs(stick) * rates[a] / 100, 0.01, 1);
            },
            3 => stick =>
            {
                double center = rcRates[a] * 10;
                double curved = Math.Abs(stick) * (Math.Pow(stick, 5) * expo + stick * (1 - expo));
                return stick * center + Math.Max(0, rates[a] * 10 - center) * curved;
            },
            _ => null,
        };
        return convert is null ? null : Array.ConvertAll(command, value => (float)convert(Math.Clamp(value / 500.0, -1, 1)));
    }
}
