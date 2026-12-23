using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;

namespace Overshoot.Tests;

/// <summary>Checks the noise analysis with sine waves whose frequency and strength are known.</summary>
public class NoiseTests
{
    private static FlightLog Make(double rate, double seconds, Func<double, double> signal, Func<double, double>? throttle = null)
    {
        int count = (int)(rate * seconds);
        double[] time = [.. Enumerable.Range(0, count).Select(i => i / rate)];
        var fields = new Dictionary<string, float[]> { ["gyroADC[0]"] = [.. time.Select(t => (float)signal(t))] };
        if (throttle is not null)
            fields["setpoint[3]"] = [.. time.Select(t => (float)(throttle(t) * 10))];
        return new FlightLog
        {
            SourceName = "test", FlightNumber = 1, Time = time, SampleRate = rate, Settings = new LogSettings(), Notices = [], Fields = fields,
        };
    }

    private static double Sine(double t, double hz, double size) => size * Math.Sin(2 * Math.PI * hz * t);

    [Theory]
    [InlineData(1000, 125, 10)]
    [InlineData(2000, 250, 3)]
    [InlineData(3200, 400, 50)]
    public void A_sine_wave_appears_at_its_frequency_with_its_strength(double rate, double hz, double size)
    {
        FlightLog log = Make(rate, 10, t => Sine(t, hz, size) + 200);
        Spectrum spectrum = Noise.CalculateSpectrum(log, log.Get("gyroADC[0]")!)!;
        (double frequency, double amplitude, _) = spectrum.StrongestPeak(20, rate / 2)!.Value;
        Assert.Equal(hz, frequency, spectrum.Step);
        Assert.InRange(amplitude / size, 0.84, 1.01); // up to 15 % lower if the frequency lies between two steps
        Assert.InRange(spectrum.Rms(20, rate / 2) / (size / Math.Sqrt(2)), 0.97, 1.03);
        Assert.Equal(rate / 2, spectrum.Frequency[^1], 6);
    }

    [Fact]
    public void Two_sine_waves_stay_separate()
    {
        FlightLog log = Make(1000, 10, t => Sine(t, 125, 10) + Sine(t, 312.5, 1));
        Spectrum spectrum = Noise.CalculateSpectrum(log, log.Get("gyroADC[0]")!)!;
        Assert.Equal(125, spectrum.StrongestPeak(20, 200)!.Value.Frequency, 2.0);
        Assert.Equal(312.5, spectrum.StrongestPeak(200, 500)!.Value.Frequency, 2.0);
        Assert.Equal(20, Spectrum.ToDecibel(10) - Spectrum.ToDecibel(1), 9);
    }

    [Fact]
    public void Throttle_map_shows_noise_only_where_it_happened()
    {
        // 25 % throttle with 100 Hz, then 75 % throttle with 300 Hz
        FlightLog log = Make(1000, 20, t => t < 10 ? Sine(t, 100, 10) : Sine(t, 300, 10), t => t < 10 ? 27 : 77);
        ThrottleMap map = Noise.CalculateThrottleMap(log, log.Get("gyroADC[0]")!)!;

        double Peak(int row) => map.Frequency[Enumerable.Range(0, map.Frequency.Length).MaxBy(i => map.Amplitude[row, i])];
        Assert.Equal(100, Peak(27 / ThrottleMap.PercentPerRow), 4.0);
        Assert.Equal(300, Peak(77 / ThrottleMap.PercentPerRow), 4.0);
        Assert.True(double.IsNaN(map.Amplitude[0, 10])); // never flown with 0 % throttle: no data instead of "no noise"
    }

    [Fact]
    public void Without_throttle_or_with_too_little_data_there_is_no_result()
    {
        FlightLog log = Make(1000, 10, t => Sine(t, 100, 1));
        Assert.Null(Noise.CalculateThrottleMap(log, log.Get("gyroADC[0]")!));
        FlightLog tiny = Make(1000, 0.2, t => Sine(t, 100, 1), _ => 50);
        Assert.Null(Noise.CalculateSpectrum(tiny, tiny.Get("gyroADC[0]")!));
        Assert.Null(Noise.CalculateThrottleMap(tiny, tiny.Get("gyroADC[0]")!));
    }
}
