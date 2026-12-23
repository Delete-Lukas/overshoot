using System.Globalization;
using System.Windows.Data;

namespace Overshoot.App.Controls;

/// <summary>True when the value equals the parameter. Connects buttons like roll/pitch/yaw to one property.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Equals(value, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}
