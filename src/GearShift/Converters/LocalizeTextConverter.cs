using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using GearShift.Services;

namespace GearShift.Converters;

/// <summary>
/// Traduce al vuelo textos cuyo valor interno se guarda en español y se muestra en el idioma
/// activo (categorías, riesgos, prioridades). Los valores internos no cambian.
/// </summary>
public sealed class LocalizeTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var text = value as string ?? value?.ToString() ?? "";
        if (text.Length == 0) return "";
        var priority = LocalizationService.PriorityLabel(text);
        return ReferenceEquals(priority, text) || priority == text ? LocalizationService.Tr(text) : priority;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}
