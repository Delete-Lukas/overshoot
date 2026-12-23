using Overshoot.App.Services;
using Overshoot.Core.Analysis;
using Overshoot.Core.Hints;

namespace Overshoot.App.Tools;

/// <summary>Starts with what the pilot feels, instead of with a chart.</summary>
public sealed class SymptomTool(AppSettings settings) : ToolViewModel("symptoms", settings,
    new ButtonsOption("symptom", "bounce", [.. Symptoms.Select(symptom => symptom.Id)]))
{
    /// <param name="Page">The page where this problem is visible, or null if no chart shows it.</param>
    /// <param name="Hints">Hints that fit to this feeling.</param>
    private sealed record Symptom(string Id, string? Page, params HintCode[] Hints);

    private static readonly Symptom[] Symptoms =
    [
        new("bounce", "step", HintCode.OvershootLowerP, HintCode.OvershootRaiseD),
        new("propwash", "propwash"),
        new("buzz", "motors", HintCode.MotorVibrates, HintCode.NoiseAfterFilters, HintCode.RpmFilterOff, HintCode.PeakInDTerm),
        new("hot", "motors", HintCode.MotorVibrates, HintCode.NoiseAfterFilters, HintCode.RpmFilterOff, HintCode.PeakInDTerm),
        new("slow", "step", HintCode.SlowRaiseP, HintCode.FiltersMayBeStrong),
        new("drift", "step", HintCode.SettlesTooLowRaiseI, HintCode.MotorsAtLimit),
        new("punch", "log", HintCode.MotorsAtLimit, HintCode.NoiseAfterFilters),
        new("flip", null),
    ];

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        string id = ((ChoiceOption)Options[0]).Value;
        Symptom symptom = Symptoms.First(s => s.Id == id);
        Hint[] found = symptom.Hints.Length == 0 ? [] : [.. TuningHints.Find(AnalysisCache.Get(flights[0], cancel)).Where(hint => symptom.Hints.Contains(hint.Code))];
        // "Nothing found" is not a proof that the pilot is wrong.
        string log = symptom.Hints.Length == 0 ? L["symptom_log_cannot"]
            : found.Length == 0 ? L["symptom_log_nothing"]
            : string.Join(Environment.NewLine, found.Select(hint => HintsTool.ToCard(hint)).Select(card => $"{card.Title}. {card.Parts[0].Text}"));
        return new ToolResult
        {
            Cards =
            [
                new Card(L[$"choice_{id}"], found.Length > 0 ? L["symptom_found"] : "",
                [
                    new(L["symptom_why"], L[$"symptom_{id}_why"]),
                    new(L["symptom_check"], L[$"symptom_{id}_check"]),
                    new(L["symptom_try"], L[$"symptom_{id}_try"]),
                    new(L["symptom_log"], log),
                ]) { PageId = symptom.Page },
            ],
        };
    }
}

/// <summary>Explains the words of the hobby in simple sentences.</summary>
public sealed class WordsTool(AppSettings settings) : ToolViewModel("words", settings, new TextOption("search"))
{
    public static readonly IReadOnlyList<string> Words =
    [
        "axes", "pid", "p", "i", "d", "f", "setpoint", "gyro", "overshoot", "step", "delay", "noise", "hz", "filter", "rpm", "propwash", "motorlimit", "tpa", "blackbox", "cli", "acro",
    ];

    protected override ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel)
    {
        string search = ((TextOption)Options[0]).Value.Trim();
        Card[] cards =
        [
            .. Words.Select(word => new Card(L[$"word_{word}"], "", [new("", L[$"word_{word}_text"])]))
                .Where(card => card.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) || card.Parts[0].Text.Contains(search, StringComparison.CurrentCultureIgnoreCase))
        ];
        return new ToolResult { Cards = cards, Notes = cards.Length == 0 ? [L["words_none"]] : [] };
    }
}
