using System.Globalization;
using System.Net;
using System.Text;
using Overshoot.App.Localization;
using Overshoot.App.Tools;
using Overshoot.Core.Logs;

namespace Overshoot.App.Services;

/// <summary>
/// Writes one web page with all important results. It needs no internet, contains no scripts and can be sent to a friend who helps with tuning.
/// </summary>
public static class ReportWriter
{
    private static Loc L => Loc.Instance;

    private static string Safe(string text) => WebUtility.HtmlEncode(text).Replace("\n", "<br>");

    public static string Create(FlightLog log, IReadOnlyList<(string Title, ToolResult Result)> pages)
    {
        var html = new StringBuilder();
        html.Append($$"""
            <!DOCTYPE html>
            <html lang="{{L.Language}}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Overshoot · {{Safe(log.SourceName)}}</title>
            <style>
            body{background:#0e1013;color:#e8eaed;font:15px/1.5 "Segoe UI",system-ui,sans-serif;max-width:1100px;margin:0 auto;padding:24px 16px}
            h1{font-size:26px;margin:0}h2{font-size:19px;margin:36px 0 8px}p{margin:6px 0}.muted{color:#9aa3af}.warn{background:#4a3a10;padding:8px 12px;border-radius:6px}
            .box{background:#14171c;border:1px solid #272c34;border-radius:6px;padding:12px 16px;margin:8px 0}.charts{display:flex;flex-wrap:wrap;gap:8px}
            .charts figure{flex:1 1 440px;max-width:560px;box-sizing:border-box;margin:0}figcaption{font-weight:600;margin-bottom:4px}svg{width:100%;height:auto;display:block}
            .scroll{overflow-x:auto}table{border-collapse:collapse}th,td{text-align:left;padding:3px 22px 3px 0;white-space:nowrap}th{color:#9aa3af;font-weight:400}
            pre{background:#14171c;border:1px solid #272c34;border-radius:6px;padding:10px 14px;overflow-x:auto}.key{display:inline-block;width:10px;height:10px;border-radius:5px;margin:0 5px 0 12px}
            </style></head><body>
            """);
        html.Append($"<h1>{Safe(L["report_title"])}</h1><p class=\"muted\">{Safe(L.Format("flight_label", log.FlightNumber, log.Duration, log.SourceName))}</p>");
        if (log.IsSynthetic)
            html.Append($"<p class=\"warn\">{Safe(L["synthetic_banner"])}</p>");
        html.Append($"<p class=\"muted\">{Safe(L["report_note"])}</p>");
        foreach ((string title, ToolResult result) in pages)
        {
            html.Append($"<h2>{Safe(title)}</h2>");
            foreach (string note in result.Notes)
                html.Append($"<p>ⓘ {Safe(note)}</p>");
            if (result.Guide is { } guide)
                AddGuide(html, guide);
            foreach (Card card in result.Cards)
            {
                html.Append($"<div class=\"box\"><b>{Safe(card.Title)}</b>{(card.HasBadge ? $" <span class=\"muted\">· {Safe(card.Badge)}</span>" : "")}");
                foreach (CardPart part in card.Parts)
                    html.Append($"<p>{(part.HasLabel ? $"<span class=\"muted\">{Safe(part.Label)}: </span>" : "")}{Safe(part.Text)}</p>");
                html.Append("</div>");
            }
            if (result.Plots.Count > 0)
            {
                html.Append("<div class=\"charts\">");
                foreach (PlotModel plot in result.Plots)
                    html.Append($"<figure class=\"box\"><figcaption>{Safe(plot.Title)}</figcaption>{Chart(plot)}</figure>");
                html.Append("</div>");
            }
            if (result.Table is { } table)
                AddTable(html, table);
            if (result.Commands.Length > 0)
                AddCommands(html, result.Commands, result.Undo, canCopy: true); // the notes above already warn about the demo
        }
        return html.Append("<p class=\"muted\">Overshoot · github.com/Delete-Lukas/overshoot</p></body></html>").ToString();
    }

    private static void AddGuide(StringBuilder html, GuideModel guide)
    {
        foreach (GuideSign sign in guide.Lights)
            html.Append($"<p>{(sign.State switch { Core.Guide.Light.Good => "✔", Core.Guide.Light.Attention => "⚠", _ => "?" })} <b>{Safe(sign.Title)}:</b> {Safe(sign.Text)}</p>");
        GuideStep step = guide.Step;
        html.Append($"<div class=\"box\"><span class=\"muted\">{Safe(step.Kind)}</span><br><b>{Safe(step.Title)}</b>");
        foreach (string text in (string[])[step.Feel, step.Why, step.Do, step.Warning])
            html.Append(text.Length > 0 ? $"<p>{Safe(text)}</p>" : "");
        html.Append("</div>");
        if (step.Commands.Length > 0)
            AddCommands(html, step.Commands, step.Undo, step.CanCopy);
        if (guide.Comparison is { } comparison)
        {
            html.Append($"<div class=\"box\"><b>{Safe(comparison.Title)}</b><p>{Safe(comparison.Text)}</p><p class=\"muted\">{Safe(comparison.Flights)}</p><p>{Safe(comparison.Settings)}</p></div>");
            AddTable(html, comparison.Values);
        }
    }

    private static void AddCommands(StringBuilder html, string commands, string undo, bool canCopy)
    {
        if (!canCopy)
            html.Append($"<p class=\"warn\">{Safe(L["guide_demo_commands"])}</p>");
        html.Append($"<p class=\"muted\">{Safe(L["sliders_commands"])}</p><pre>{WebUtility.HtmlEncode(commands)}</pre>");
        if (undo.Length > 0)
            html.Append($"<p class=\"muted\">{Safe(L["commands_undo"])}</p><pre>{WebUtility.HtmlEncode(undo)}</pre>");
    }

    private static void AddTable(StringBuilder html, Table table)
    {
        html.Append("<div class=\"scroll\"><table><tr>");
        foreach (string header in table.Headers)
            html.Append($"<th>{Safe(header)}</th>");
        html.Append("</tr>");
        foreach (TableRow row in table.Rows)
            html.Append($"<tr>{string.Concat(row.Cells.Select(cell => $"<td>{Safe(cell)}</td>"))}</tr>");
        html.Append("</table></div>");
    }

    /// <summary>Draws a line chart as SVG, a picture made of text that stays sharp at every size.</summary>
    private static string Chart(PlotModel plot)
    {
        const double width = 520, height = 250, left = 46, right = 24, top = 8, bottom = 24;
        if (plot.Lines.Count == 0)
            return $"<p class=\"muted\">{Safe(plot.Message.Length > 0 ? plot.Message : L["report_only_in_app"])}</p>";
        (double X, double Y)[] all = [.. plot.Lines.SelectMany(line => line.X.Zip(line.Y)).Where(p => double.IsFinite(p.First) && double.IsFinite(p.Second))
            .Where(p => plot.XRange is not { } range || (p.First >= range.From && p.First <= range.To)).Select(p => (p.First, p.Second))];
        if (all.Length == 0)
            return "";
        (double x1, double x2) = plot.XRange ?? (all.Min(p => p.X), all.Max(p => p.X));
        (double y1, double y2) = plot.YRange ?? (all.Min(p => p.Y), all.Max(p => p.Y));
        if (x2 <= x1)
            x2 = x1 + 1;
        double room = plot.YRange is null ? Math.Max(1e-9, (y2 - y1) * 0.05) : 0;
        (y1, y2) = (y1 - room, y2 + room);
        double X(double x) => left + (x - x1) / (x2 - x1) * (width - left - right);
        double Y(double y) => height - bottom - (Math.Clamp(y, y1, y2) - y1) / (y2 - y1) * (height - top - bottom);
        static string N(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

        var svg = new StringBuilder($"<svg viewBox=\"0 0 {N(width)} {N(height)}\" role=\"img\" aria-label=\"{Safe(plot.Title)}\" font-size=\"11\" fill=\"#9aa3af\">");
        foreach (double tick in Ticks(y1, y2))
            svg.Append($"<path d=\"M{N(left)} {N(Y(tick))}H{N(width - right)}\" stroke=\"#272c34\"/><text x=\"{N(left - 5)}\" y=\"{N(Y(tick) + 4)}\" text-anchor=\"end\">{tick.ToString("0.###", L.Culture)}</text>");
        foreach (double tick in Ticks(x1, x2))
            svg.Append($"<text x=\"{N(X(tick))}\" y=\"{N(height - 7)}\" text-anchor=\"middle\">{tick.ToString("0.###", L.Culture)} {Safe(plot.XUnit)}</text>");
        foreach (PlotLine line in plot.Lines)
        {
            svg.Append($"<path fill=\"none\" stroke=\"{Safe(line.Color)}\" stroke-width=\"1.6\"{(line.Dashed ? " stroke-dasharray=\"3 3\"" : "")} d=\"");
            bool isDrawing = false;
            // More points than pixels would only make the file large.
            int skip = Math.Max(1, line.X.Length / 1500);
            for (int i = 0; i < line.X.Length; i += skip)
            {
                bool isInside = double.IsFinite(line.X[i]) && double.IsFinite(line.Y[i]) && line.X[i] >= x1 && line.X[i] <= x2;
                if (isInside)
                    svg.Append($"{(isDrawing ? 'L' : 'M')}{N(X(line.X[i]))} {N(Y(line.Y[i]))}");
                isDrawing = isInside;
            }
            svg.Append("\"/>");
        }
        svg.Append("</svg><div>");
        foreach (PlotLine line in plot.Lines)
            svg.Append($"<span class=\"key\" style=\"background:{Safe(line.Color)}\"></span>{Safe(line.Name)}");
        svg.Append($"{(plot.YUnit.Length > 0 ? $"<span class=\"muted\"> · {Safe(plot.YUnit)}</span>" : "")}</div>");
        return svg.ToString();
    }

    /// <summary>Round numbers for an axis.</summary>
    private static IEnumerable<double> Ticks(double from, double to)
    {
        double rough = (to - from) / 5, power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        double step = power * (rough / power < 1.5 ? 1 : rough / power < 3.5 ? 2 : rough / power < 7.5 ? 5 : 10);
        for (double tick = Math.Ceiling(from / step) * step; tick <= to + step * 1e-6; tick += step)
            yield return Math.Abs(tick) < step * 1e-6 ? 0 : tick;
    }
}
