using CommunityToolkit.Mvvm.ComponentModel;
using Overshoot.App.Localization;
using Overshoot.Core.Logs;

namespace Overshoot.App.ViewModels;

public sealed record SettingsGroupViewModel(string Title, IReadOnlyList<KeyValuePair<string, string>> Items);

/// <summary>One flight in the flight picker, with the facts for the side panel.</summary>
public sealed partial class FlightViewModel(FlightLog log) : ObservableObject
{
    /// <summary>Also shown in the tools, next to the selected flight.</summary>
    [ObservableProperty]
    public partial bool IsCompared { get; set; }

    /// <summary>The selected flight is always included in a comparison.</summary>
    [ObservableProperty]
    public partial bool IsMain { get; set; }

    /// <summary>The colour of this flight in comparisons, or null if it is not included.</summary>
    [ObservableProperty]
    public partial string? Color { get; set; }

    /// <summary>The selected time range. Every flight remembers its own.</summary>
    public (double Start, double End)? Range { get; set; }

    /// <summary>Short name for legends.</summary>
    public string ShortName { get; set; } = "";

    private static Loc L => Loc.Instance;

    public FlightLog Log { get; } = log;

    public string Label => L.Format("flight_label", Log.FlightNumber, Log.Duration, Log.SourceName);

    public string FileText => Log.SourceName;

    public string DurationText => L.Format("value_seconds", Log.Duration);

    public string RateText => L.Format("value_rate", Log.SampleRate);

    public string SamplesText => Log.SampleCount.ToString("N0", L.Culture);

    public string FirmwareText => FirstSetting("Firmware revision", "firmwareRevision");

    public string CraftText => FirstSetting("Craft name", "craftName");

    public IReadOnlyList<string> Notices => [.. Log.Notices.Select(n => L.Format($"notice_{n.Code}", n.Values))];

    public bool HasNotices => Log.Notices.Count > 0;

    public bool HasSettings => Log.Settings.Count > 0;

    public IReadOnlyList<SettingsGroupViewModel> SettingGroups =>
    [
        .. Log.Settings.All
            .GroupBy(setting => LogSettings.GroupOf(setting.Key))
            .OrderBy(group => group.Key)
            .Select(group => new SettingsGroupViewModel(L[$"settings_{group.Key}"], [.. group]))
    ];

    /// <summary>An empty name tells WPF that every text of this object changed.</summary>
    public void RefreshTexts() => OnPropertyChanged("");

    private string FirstSetting(params string[] keys)
    {
        foreach (string key in keys)
        {
            if (Log.Settings.Get(key) is { Length: > 0 } value)
                return value;
        }
        return L["not_in_file"];
    }
}
