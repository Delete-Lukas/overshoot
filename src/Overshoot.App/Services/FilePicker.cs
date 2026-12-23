using Microsoft.Win32;
using Overshoot.App.Localization;

namespace Overshoot.App.Services;

/// <summary>Asks the user for files. An interface, so tests can run without opening windows.</summary>
public interface IFilePicker
{
    IReadOnlyList<string> PickLogs();

    string? PickSaveCsv(string suggestedName);

    string? PickSavePng(string suggestedName);

    string? PickSaveHtml(string suggestedName);
}

public sealed class FilePicker : IFilePicker
{
    public IReadOnlyList<string> PickLogs()
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = $"{Loc.Instance["file_filter_logs"]}|*.csv;*.bbl;*.bfl|{Loc.Instance["file_filter_all"]}|*.*",
        };
        return dialog.ShowDialog() == true ? dialog.FileNames : [];
    }

    public string? PickSaveCsv(string suggestedName) => PickSave(suggestedName, ".csv", "CSV|*.csv");

    public string? PickSavePng(string suggestedName) => PickSave(suggestedName, ".png", "PNG|*.png");

    public string? PickSaveHtml(string suggestedName) => PickSave(suggestedName, ".html", "HTML|*.html");

    private static string? PickSave(string suggestedName, string ending, string filter)
    {
        var dialog = new SaveFileDialog { FileName = suggestedName, DefaultExt = ending, Filter = filter };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
