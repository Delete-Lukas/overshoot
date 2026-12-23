using Overshoot.Core.Logs;

namespace Overshoot.Tests;

public class LogSettingsTests
{
    private static LogSettings Make(params (string Key, string Value)[] values)
    {
        var settings = new LogSettings();
        foreach ((string key, string value) in values)
            settings.Set(key, value);
        return settings;
    }

    [Theory]
    [InlineData("125", "1", "1", 8000)]
    [InlineData("125", "2", "2", 2000)]
    [InlineData("250", "1", "1/2", 2000)]
    public void Expected_sample_rate_comes_from_the_settings(string looptime, string pidDivider, string interval, double expected) =>
        Assert.Equal(expected, Make(("looptime", looptime), ("pid_process_denom", pidDivider), ("P interval", interval)).ExpectedSampleRate!.Value, 6);

    [Fact]
    public void Missing_or_strange_settings_are_unknown_and_never_guessed()
    {
        Assert.Null(Make().ExpectedSampleRate);
        Assert.Null(Make(("looptime", "125")).ExpectedSampleRate);
        Assert.Null(Make(("looptime", "0"), ("pid_process_denom", "1"), ("P interval", "1")).ExpectedSampleRate);
        Assert.Null(Make(("looptime", "abc")).GetNumber("looptime"));
        Assert.Null(Make().GyroScale);
    }

    [Theory]
    [InlineData("0x3f800000", 1)]
    [InlineData("0x3F000000", 0.5)]
    [InlineData("1.0", 1)]
    public void Gyro_scale_is_read_from_float_bits(string text, double expected) =>
        Assert.Equal(expected, Make(("gyro_scale", text)).GyroScale);

    [Theory]
    [InlineData("rollPID", SettingGroup.Pid)]
    [InlineData("d_min", SettingGroup.Pid)]
    [InlineData("gyro_lpf1_static_hz", SettingGroup.Filter)]
    [InlineData("dterm_lowpass_hz", SettingGroup.Filter)]
    [InlineData("dyn_notch_count", SettingGroup.Filter)]
    [InlineData("looptime", SettingGroup.Logging)]
    [InlineData("vbatref", SettingGroup.Other)]
    public void Settings_are_sorted_into_groups(string key, SettingGroup expected) =>
        Assert.Equal(expected, LogSettings.GroupOf(key));
}
