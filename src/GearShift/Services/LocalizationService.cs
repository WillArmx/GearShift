using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;

namespace GearShift.Services;

// Cambia el diccionario de idioma (ES / EN) en tiempo de ejecución sin reiniciar.
public static class LocalizationService
{
    public static string CurrentLanguage { get; private set; } = "es";

    /// <summary>Se dispara tras cambiar el diccionario, para refrescar textos generados en código.</summary>
    public static event EventHandler? LanguageChanged;

    // Diccionario español → inglés incrustado en el ejecutable (Localization/es-en.tsv).
    // Se carga una sola vez y se comparte entre la UI y el motor.
    private static readonly Lazy<Dictionary<string, string>> SpanishToEnglish = new(LoadTranslations);

    public static string Normalize(string? lang)
        => string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "es";

    /// <summary>Fija el idioma de los mensajes sin tocar diccionarios WPF (motor en segundo plano).</summary>
    public static void SetLanguageCode(string? language)
    {
        CurrentLanguage = Normalize(language);
    }

    public static void Apply(string? language)
    {
        var normalized = Normalize(language);
        SetLanguageCode(normalized);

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

    /// <summary>
    /// Traduce un texto generado en código. En español devuelve el original; en inglés busca
    /// la correspondencia exacta en la tabla incrustada y, si no existe, conserva el original.
    /// </summary>
    public static string Tr(string text)
    {
        if (string.IsNullOrEmpty(text) || CurrentLanguage != "en") return text;
        return SpanishToEnglish.Value.TryGetValue(text, out var english) ? english : text;
    }

    /// <summary>Traduce la etiqueta visible de una prioridad sin alterar su valor interno.</summary>
    public static string PriorityLabel(string? priority)
    {
        var en = CurrentLanguage == "en";
        return priority?.Trim().ToLowerInvariant() switch
        {
            "idle" => en ? "Idle" : "Inactivo",
            "belownormal" => en ? "Below normal" : "Por debajo de lo normal",
            "normal" => "Normal",
            "abovenormal" => en ? "Above normal" : "Por encima de lo normal",
            "high" => en ? "High" : "Alta",
            _ => priority ?? ""
        };
    }

    /// <summary>Traduce una plantilla de formato y la rellena con los argumentos indicados.</summary>
    public static string Tr(string format, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture, Tr(format), args);

    /// <summary>
    /// Traduce una cadena interpolada: los huecos se convierten en {0}, {1}… para buscar la
    /// plantilla en la tabla y después se rellena con los valores originales.
    /// </summary>
    public static string Tr(ref TranslationHandler handler)
        => handler.ToStringAndClear();

    private static Dictionary<string, string> LoadTranslations()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var assembly = typeof(LocalizationService).Assembly;
            var resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.EndsWith("es-en.tsv", StringComparison.OrdinalIgnoreCase));
            if (resourceName is null) return map;

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream is null) return map;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                var spanish = Unescape(line.Substring(0, tab));
                var english = Unescape(line.Substring(tab + 1));
                if (spanish.Length > 0 && english.Length > 0) map[spanish] = english;
            }
        }
        catch
        {
            // Si el recurso falta o está dañado, la aplicación sigue funcionando en el idioma original.
        }
        return map;
    }

    // En el TSV los saltos de línea se guardan como \n para que cada entrada ocupe una sola línea.
    private static string Unescape(string value)
        => value.Contains("\\n", StringComparison.Ordinal)
            ? value.Replace("\\n", "\n", StringComparison.Ordinal)
            : value;
}

/// <summary>Genera la plantilla de una cadena interpolada para pasarla por <see cref="LocalizationService.Tr(string)"/>.</summary>
[InterpolatedStringHandler]
public ref struct TranslationHandler
{
    private readonly StringBuilder _format;
    private readonly List<object?> _values;

    public TranslationHandler(int literalLength, int formattedCount)
    {
        _format = new StringBuilder(literalLength + formattedCount * 8);
        _values = new List<object?>(formattedCount);
    }

    public void AppendLiteral(string value)
    {
        // Las llaves literales deben seguir escapadas en la plantilla de formato.
        if (value.IndexOf('{') < 0 && value.IndexOf('}') < 0)
        {
            _format.Append(value);
            return;
        }
        foreach (var c in value)
        {
            if (c == '{') _format.Append("{{");
            else if (c == '}') _format.Append("}}");
            else _format.Append(c);
        }
    }

    public void AppendFormatted<T>(T value) => Append(value, 0, null);

    public void AppendFormatted<T>(T value, string? format) => Append(value, 0, format);

    public void AppendFormatted<T>(T value, int alignment) => Append(value, alignment, null);

    public void AppendFormatted<T>(T value, int alignment, string? format) => Append(value, alignment, format);

    private void Append<T>(T value, int alignment, string? format)
    {
        _format.Append('{').Append(_values.Count);
        if (alignment != 0)
            _format.Append(',').Append(alignment.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(format))
            _format.Append(':').Append(format);
        _format.Append('}');
        _values.Add(value);
    }

    public string ToStringAndClear()
    {
        var template = LocalizationService.Tr(_format.ToString());
        var args = _values.Count == 0 ? Array.Empty<object?>() : _values.ToArray();
        return string.Format(CultureInfo.CurrentCulture, template, args);
    }
}
