using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Overshoot.App.Localization;

namespace Overshoot.App.Tools;

/// <summary>Something the user can choose above the charts of a tool. Choices are remembered for the next start.</summary>
public abstract partial class ToolOption(string key) : ObservableObject
{
    public string Key { get; } = key;

    public string Label => Loc.Instance[$"option_{Key}"];

    public event Action? Changed;

    /// <summary>Options that do nothing at the moment are hidden.</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;

    /// <summary>The choice as text, for saving.</summary>
    public abstract string Saved { get; set; }

    public abstract void Reset();

    protected void NotifyChanged() => Changed?.Invoke();

    public virtual void RefreshTexts() => OnPropertyChanged(nameof(Label));
}

public sealed partial class ToggleOption(string key, bool standard) : ToolOption(key)
{
    private readonly bool _standard = standard;

    [ObservableProperty]
    public partial bool Value { get; set; } = standard;

    public override string Saved { get => Value ? "1" : "0"; set => Value = value == "1"; }

    public override void Reset() => Value = _standard;

    partial void OnValueChanged(bool value) => NotifyChanged();
}

/// <param name="Name">What the user sees.</param>
public sealed record Choice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A list with one selected entry. The names are looked up as "choice_" + id.</summary>
public partial class ChoiceOption(string key, string standard, params string[] ids) : ToolOption(key)
{
    public IReadOnlyList<Choice> Choices { get; private set; } = MakeChoices(ids);

    [ObservableProperty]
    public partial int Index { get; set; } = Array.IndexOf(ids, standard);

    public string Value => ids[Math.Clamp(Index, 0, ids.Length - 1)];

    public override string Saved
    {
        get => Value;
        set
        {
            if (Array.IndexOf(ids, value) is >= 0 and var index)
                Index = index;
        }
    }

    public override void Reset() => Index = Array.IndexOf(ids, standard);

    public override void RefreshTexts()
    {
        base.RefreshTexts();
        int index = Index;
        Choices = MakeChoices(ids);
        OnPropertyChanged(nameof(Choices));
        // The list on the screen loses its selection when its entries are replaced.
        Index = -1;
        Index = index;
    }

    partial void OnIndexChanged(int value)
    {
        if (value >= 0)
            NotifyChanged();
    }

    private static Choice[] MakeChoices(string[] ids) => [.. ids.Select(id => new Choice(id, Loc.Instance[$"choice_{id}"]))];
}

/// <summary>The same as a list, but all choices are visible as buttons.</summary>
public sealed class ButtonsOption(string key, string standard, params string[] ids) : ChoiceOption(key, standard, ids);

/// <summary>A number with a slider.</summary>
public sealed partial class NumberOption(string key, double standard, double min, double max, double step, string unit = "") : ToolOption(key)
{
    /// <summary>The value without any change.</summary>
    public double Start { get; private set; } = standard;

    public double Min { get; private set; } = min;

    public double Max { get; private set; } = max;

    /// <summary>Another starting value and range, for example the PIDs of another flight.</summary>
    public void StartAt(double start, double lowest, double highest)
    {
        // First a range that contains the old and the new value, otherwise the slider on the screen would change the value.
        (Min, Max) = (Math.Min(Value, lowest), Math.Max(Value, highest));
        OnPropertyChanged(nameof(Min));
        OnPropertyChanged(nameof(Max));
        Value = Start = start;
        (Min, Max) = (lowest, highest);
        OnPropertyChanged(nameof(Min));
        OnPropertyChanged(nameof(Max));
    }

    public double Step => step;

    public string Unit => unit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    public partial double Value { get; set; } = standard;

    /// <summary>The number for the text box. Unreadable input is ignored.</summary>
    public string Text
    {
        get => Value.ToString("0.###", Loc.Instance.Culture);
        set
        {
            if (double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
                Value = Math.Clamp(number, Min, Max);
            OnPropertyChanged();
        }
    }

    public override string Saved
    {
        get => Value.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
                Value = Math.Clamp(number, Min, Max);
        }
    }

    public override void Reset() => Value = Start;

    partial void OnValueChanged(double value) => NotifyChanged();
}

/// <summary>A text to search for.</summary>
public sealed partial class TextOption(string key) : ToolOption(key)
{
    [ObservableProperty]
    public partial string Value { get; set; } = "";

    // A search is not remembered, otherwise the list would look incomplete after the next start.
    public override string Saved { get => ""; set { } }

    public override void Reset() => Value = "";

    partial void OnValueChanged(string value) => NotifyChanged();
}
