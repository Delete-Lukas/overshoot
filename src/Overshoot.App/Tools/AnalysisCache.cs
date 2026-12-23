using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Overshoot.Core.Analysis;
using Overshoot.Core.Logs;

namespace Overshoot.App.Tools;

/// <summary>
/// Several pages need the same analysis. It is remembered for each open flight, so changing the page is quick.
/// When a flight is closed, its analysis is forgotten too.
/// </summary>
internal static class AnalysisCache
{
    private sealed record Entry((double Start, double End)? Range, FlightAnalysis Analysis);

    private static readonly ConditionalWeakTable<FlightLog, Entry> Entries = [];

    private static readonly ConditionalWeakTable<FlightAnalysis, ConcurrentDictionary<Axis, IReadOnlyList<QuadModelFit>>> Models = [];

    /// <summary>The learned model of one axis.</summary>
    public static IReadOnlyList<QuadModelFit> GetModels(ToolInput flight, Axis axis, CancellationToken cancel)
    {
        FlightAnalysis analysis = Get(flight, cancel);
        return Models.GetValue(analysis, _ => []).GetOrAdd(axis, _ => QuadModelFit.CalculateWithParts(flight.Log, axis, analysis.Steps[(int)axis], flight.Range, cancel));
    }

    public static FlightAnalysis Get(ToolInput flight, CancellationToken cancel)
    {
        if (Entries.TryGetValue(flight.Log, out Entry? entry) && entry.Range == flight.Range)
            return entry.Analysis;
        FlightAnalysis analysis = FlightAnalysis.Calculate(flight.Log, flight.Range, cancel);
        Entries.AddOrUpdate(flight.Log, new Entry(flight.Range, analysis));
        return analysis;
    }
}
