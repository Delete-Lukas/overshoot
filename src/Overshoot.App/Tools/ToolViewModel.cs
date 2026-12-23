using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Overshoot.App.Localization;
using Overshoot.App.Services;
using Overshoot.Core.Logs;

namespace Overshoot.App.Tools;

/// <summary>One page of the program.</summary>
public class PageViewModel(string id) : ObservableObject
{
    public string Id { get; } = id;

    public string Title => Loc.Instance[$"page_{Id}"];

    public virtual void RefreshTexts() => OnPropertyChanged(nameof(Title));
}

/// <summary>A flight as input for a tool.</summary>
/// <param name="Range">The selected part in seconds, or null for the whole flight.</param>
/// <param name="Name">Short name for legends.</param>
public sealed record ToolInput(FlightLog Log, (double Start, double End)? Range, string Name, string Color);

/// <summary>
/// A page with charts and a table. Every tool only has to say which options it has and how the result is
/// calculated. This class does the rest: calculating in the background, cancelling and remembering options.
/// </summary>
public abstract partial class ToolViewModel : PageViewModel
{
    private readonly AppSettings _settings;
    private IReadOnlyList<ToolInput> _flights = [];
    private CancellationTokenSource? _running;
    private bool _isOutdated = true;
    private bool _isActive;
    private bool _isResetting;

    protected ToolViewModel(string id, AppSettings settings, params ToolOption[] options) : base(id)
    {
        _settings = settings;
        Options = options;
        foreach (ToolOption option in options)
        {
            if (settings.ToolOptions.GetValueOrDefault($"{id}.{option.Key}") is { } saved)
                option.Saved = saved;
            option.Changed += () => OnOptionChanged(option);
        }
    }

    public IReadOnlyList<ToolOption> Options { get; }

    [ObservableProperty]
    public partial ToolResult Result { get; private set; } = ToolResult.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    /// <summary>The calculation that runs right now. Tests wait for it.</summary>
    public Task Calculation { get; private set; } = Task.CompletedTask;

    protected static Loc L => Loc.Instance;

    public string Help => L[$"help_{Id}"];

    /// <summary>Runs in the background, so it must not touch the window.</summary>
    protected abstract ToolResult Calculate(IReadOnlyList<ToolInput> flights, CancellationToken cancel);

    /// <summary>Called when another flight becomes the main one, for example to take over its settings.</summary>
    protected virtual void OnMainFlightChanged(FlightLog log) { }

    /// <summary>The result with the current options, also for a page that is not open. Used for the report.</summary>
    public ToolResult CalculateNow(CancellationToken cancel) => _flights.Count == 0 ? ToolResult.Empty : Calculate(_flights, cancel);

    public void SetFlights(IReadOnlyList<ToolInput> flights)
    {
        bool isNew = flights.Count > 0 && (_flights.Count == 0 || flights[0].Log != _flights[0].Log);
        _flights = flights;
        if (isNew)
        {
            _isResetting = true;
            OnMainFlightChanged(flights[0].Log);
            _isResetting = false;
        }
        Invalidate();
    }

    /// <summary>Hidden tools wait with their calculation until they are opened.</summary>
    public void SetActive(bool active)
    {
        _isActive = active;
        if (active && _isOutdated)
            Start();
    }

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        OnPropertyChanged(nameof(Help));
        _isResetting = true;
        foreach (ToolOption option in Options)
            option.RefreshTexts();
        _isResetting = false;
        Invalidate();
    }

    [RelayCommand]
    private void Reset()
    {
        _isResetting = true;
        foreach (ToolOption option in Options)
        {
            option.Reset();
            _settings.ToolOptions.Remove($"{Id}.{option.Key}");
        }
        if (_flights.Count > 0)
            OnMainFlightChanged(_flights[0].Log);
        _isResetting = false;
        _settings.TrySave();
        Invalidate();
    }

    private void OnOptionChanged(ToolOption option)
    {
        if (_isResetting)
            return;
        // If saving fails, the choice is only forgotten at the next start.
        _settings.ToolOptions[$"{Id}.{option.Key}"] = option.Saved;
        _settings.TrySave();
        Invalidate();
    }

    private void Invalidate()
    {
        _isOutdated = true;
        if (_isActive)
            Start();
    }

    private void Start() => Calculation = RunAsync();

    private async Task RunAsync()
    {
        _running?.Cancel();
        if (_flights.Count == 0)
        {
            Result = ToolResult.Empty;
            return;
        }
        using var running = new CancellationTokenSource();
        _running = running;
        _isOutdated = false;
        IsBusy = true;
        try
        {
            // While a slider is moving, only the last position is calculated.
            await Task.Delay(60, running.Token);
            IReadOnlyList<ToolInput> flights = _flights;
            ToolResult result = await Task.Run(() => Calculate(flights, running.Token), running.Token);
            if (_running == running)
                Result = result;
        }
        catch (OperationCanceledException)
        {
            // Something newer is already being calculated.
        }
        finally
        {
            if (_running == running)
            {
                _running = null;
                IsBusy = false;
            }
        }
    }
}
