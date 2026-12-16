using System;
using System.Linq;
using System.Windows;

namespace GearShift.Services;

// Cambia el diccionario de idioma (ES / EN) en tiempo de ejecución sin reiniciar.
public static class LocalizationService
{
    public static string CurrentLanguage { get; private set; } = "es";

    /// <summary>Se dispara tras cambiar el diccionario, para refrescar textos generados en código.</summary>
    public static event EventHandler? LanguageChanged;

    public static string Normalize(string? lang)
        => string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "es";

    public static void Apply(string? language)
    {
        var normalized = Normalize(language);
        CurrentLanguage = normalized;

        var app = Application.Current;
        if (app is null) return;

        var sourceUri = new Uri($"Themes/Strings.{normalized}.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = sourceUri };

        var merged = app.Resources.MergedDictionaries;
        var existing = merged.FirstOrDefault(d =>
            d.Source is not null &&
            d.Source.OriginalString.Contains("Strings.", StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            var index = merged.IndexOf(existing);
            merged[index] = dict;
        }
        else
        {
            merged.Add(dict);
        }

        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string T(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key) is string value && !string.IsNullOrEmpty(value))
            return value;
        return fallback;
    }
}
