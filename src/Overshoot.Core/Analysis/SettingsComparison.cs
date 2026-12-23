using Overshoot.Core.Logs;

namespace Overshoot.Core.Analysis;

/// <summary>A setting that is different in two logs. Null means that the log does not contain it.</summary>
public sealed record SettingDifference(string Key, string? First, string? Second)
{
    /// <summary>All differences, PIDs first, then filters, then the rest.</summary>
    public static IReadOnlyList<SettingDifference> Find(LogSettings first, LogSettings second) =>
    [
        .. first.All.Concat(second.All)
            .Select(setting => setting.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(key => new SettingDifference(key, first.Get(key), second.Get(key)))
            .Where(difference => difference.First != difference.Second)
            .OrderBy(difference => LogSettings.GroupOf(difference.Key))
    ];
}
