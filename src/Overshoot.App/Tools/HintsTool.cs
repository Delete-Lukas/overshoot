using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;
using static Overshoot.App.Tools.ToolTexts;

namespace Overshoot.App.Tools;

/// <summary>Shows the tuning hints with their evidence.</summary>
public sealed class HintsTool(AppSettings settings) : ToolViewModel("hints", settings)
{
    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        // Hints are about one flight, so only the main one is used.
        FlightAnalysis analysis = FlightAnalysis.Calculate(flights[0].Log, flights[0].Range, cancel);
        var notes = new List<string> { L["hints_rules"], L["hints_motor_temperature"] };
        if (flights.Count > 1)
            notes.Add(L.Format("hints_only_main", flights[0].Name));
        return new ToolResult { Cards = [.. TuningHints.Find(analysis).Select(ToCard)], Notes = notes };
    }

    public static Card ToCard(Hint hint)
    {
        string title = L[$"hint_{hint.Code}"];
        return new Card(
            hint.Axis is { } axis ? $"{Name(axis)}: {title}" : title,
            hint.Confidence is { } confidence ? L[$"confidence_{confidence}"] : "",
            L.Format($"hint_{hint.Code}_evidence", hint.Values),
            hint.Confidence is null ? "" : L.Format($"hint_{hint.Code}_change", hint.Values));
    }
}
