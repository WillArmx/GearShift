using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace GearShift.Services;

public enum ThemeMode
{
    Auto,
    Dark,
    Light
}

/// <summary>Colores resueltos para un tema. Todos los degradados derivan del acento del sistema.</summary>
public sealed class ThemePalette
{
    public required bool IsLight { get; init; }
    public required Color Bg { get; init; }
    public required Color Sidebar { get; init; }
    public required Color Surface { get; init; }
    public required Color Surface2 { get; init; }
    public required Color Surface3 { get; init; }
    public required Color Border { get; init; }
    public required Color Text { get; init; }
    public required Color Muted { get; init; }
    public required Color Accent { get; init; }
    public required Color Accent2 { get; init; }
    public required Color AccentHover { get; init; }
    public required Color AccentSoft { get; init; }
    public required Color AccentBorder { get; init; }
    public required Color AccentText { get; init; }
    public required Color OnAccent { get; init; }
    public required Color Success { get; init; }
    public required Color Warn { get; init; }
    public required Color Danger { get; init; }
    public required Color DangerSoft { get; init; }
    public required Color DangerBorder { get; init; }
    public required Color Hairline { get; init; }
    public required Color ControlBorder { get; init; }
    public required Color HoverBorder { get; init; }
    public required Color Thumb { get; init; }
    public required Color RowAlt { get; init; }
    public required Color ChartGrid { get; init; }
}

/// <summary>
/// Aplica la paleta activa sobre los recursos de la aplicación. Las vistas usan
/// DynamicResource, así que reemplazar el pincel propaga el cambio sin recrear controles.
/// </summary>
public static class ThemeService
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    private static readonly Color FallbackAccent = Color.FromRgb(0xF4, 0xA2, 0x61);

    private static System.Threading.Timer? _watcher;
    private static ThemeMode _mode = ThemeMode.Auto;
    private static bool _followAccent = true;
    private static int _watchGuard;

    public static ThemePalette Current { get; private set; } = Build(ThemeMode.Dark, FallbackAccent);
    public static ThemeMode EffectiveMode => Current.IsLight ? ThemeMode.Light : ThemeMode.Dark;

    /// <summary>Se dispara cuando el tema efectivo cambia (incluye cambios del sistema en modo Auto).</summary>
    public static event Action? ThemeChanged;

    public static ThemeMode ParseMode(string? value) => value switch
    {
        "Light" => ThemeMode.Light,
        "Dark" => ThemeMode.Dark,
        _ => ThemeMode.Auto
    };

    public static string ToSettingValue(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "Light",
        ThemeMode.Dark => "Dark",
        _ => "Auto"
    };

    /// <summary>Aplica el tema. Devuelve true si el tema efectivo cambió.</summary>
    public static bool Apply(ThemeMode mode, bool followAccent = true)
    {
        _mode = mode;
        _followAccent = followAccent;

        var palette = Build(mode, GetAccentColor());
        var changed = palette.IsLight != Current.IsLight || palette.Accent != Current.Accent;
        Current = palette;
        PushToResources(palette);
        // La ventana (marco DWM) y las páginas con pinceles propios también deben reaccionar
        // cuando el cambio viene del usuario, no solo cuando lo detecta el vigilante del sistema.
        if (changed) ThemeChanged?.Invoke();
        return changed;
    }

    public static void StartWatching()
    {
        if (_watcher is not null) return;
        // Sondeo ligero de dos claves de registro: reactiva a cambios de tema o de color de acento
        // sin depender de mensajes internos de Explorer.
        _watcher = new System.Threading.Timer(_ => Poll(), null, 3000, 4000);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public static void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
        try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
            Poll();
    }

    private static void Poll()
    {
        if (_mode != ThemeMode.Auto) return;
        if (System.Threading.Interlocked.Exchange(ref _watchGuard, 1) == 1) return;
        try
        {
            var app = Application.Current;
            if (app is null) return;

            // La detección es barata y se puede hacer en el hilo del temporizador, pero la
            // aplicación de la paleta se hace en el hilo de UI y se recalcula allí: así un
            // cambio manual de tema ocurrido mientras tanto nunca se pisa con datos obsoletos.
            var palette = Build(ThemeMode.Auto, GetAccentColor());
            if (palette.IsLight == Current.IsLight && palette.Accent == Current.Accent) return;

            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_mode != ThemeMode.Auto) return;
                var latest = Build(ThemeMode.Auto, GetAccentColor());
                if (latest.IsLight == Current.IsLight && latest.Accent == Current.Accent) return;
                Current = latest;
                PushToResources(latest);
                ThemeChanged?.Invoke();
            }));
        }
        catch { }
        finally
        {
            System.Threading.Interlocked.Exchange(ref _watchGuard, 0);
        }
    }

    public static ThemeMode SystemMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int light) return light == 0 ? ThemeMode.Dark : ThemeMode.Light;
        }
        catch { }
        return ThemeMode.Dark;
    }

    /// <summary>
    /// Acento del sistema. Windows lo guarda como 0xAABBGGRR en AccentColorMenu.
    /// </summary>
    public static Color GetAccentColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AccentKey);
            if (key?.GetValue("AccentColorMenu") is int raw)
            {
                var value = unchecked((uint)raw);
                var r = (byte)(value & 0xFF);
                var g = (byte)((value >> 8) & 0xFF);
                var b = (byte)((value >> 16) & 0xFF);
                if (r + g + b > 24) return Color.FromRgb(r, g, b);
            }
        }
        catch { }
        return FallbackAccent;
    }

    private static ThemePalette Build(ThemeMode mode, Color systemAccent)
    {
        var light = mode switch
        {
            ThemeMode.Light => true,
            ThemeMode.Dark => false,
            _ => SystemMode() == ThemeMode.Light
        };

        var accent = _followAccent ? systemAccent : FallbackAccent;
        if (light && Luminance(accent) > 0.62) accent = Darken(accent, 0.42);

        return light ? BuildLight(accent) : BuildDark(accent);
    }

    private static ThemePalette BuildDark(Color accent) => new()
    {
        IsLight = false,
        Bg = Rgb(0x0A0D11),
        Sidebar = Rgb(0x0E1217),
        Surface = Rgb(0x14191F),
        Surface2 = Rgb(0x1B2128),
        Surface3 = Rgb(0x252D37),
        Border = Rgb(0x2E3945),
        Text = Rgb(0xF5F7FA),
        Muted = Rgb(0xB5BECD),
        Accent = accent,
        Accent2 = Blend(accent, Colors.White, 0.42),
        AccentHover = Blend(accent, Colors.White, 0.18),
        AccentSoft = WithAlpha(accent, 0x24),
        AccentBorder = WithAlpha(accent, 0x66),
        AccentText = Blend(accent, Colors.White, 0.28),
        OnAccent = Luminance(accent) > 0.25 ? Rgb(0x17110B) : Colors.White,
        Success = Rgb(0x62D9AA),
        Warn = Rgb(0xF3C969),
        Danger = Rgb(0xFF7885),
        DangerSoft = WithAlpha(Rgb(0xFF7885), 0x1F),
        DangerBorder = WithAlpha(Rgb(0xFF7885), 0x59),
        Hairline = WithAlpha(Colors.White, 0x14),
        ControlBorder = WithAlpha(Colors.White, 0x24),
        HoverBorder = WithAlpha(Colors.White, 0x3D),
        Thumb = WithAlpha(Colors.White, 0x40),
        RowAlt = WithAlpha(Colors.White, 0x06),
        ChartGrid = WithAlpha(Colors.White, 0x1C)
    };

    private static ThemePalette BuildLight(Color accent) => new()
    {
        IsLight = true,
        Bg = Rgb(0xF5F6F8),
        Sidebar = Rgb(0xECEFF3),
        Surface = Rgb(0xFFFFFF),
        Surface2 = Rgb(0xF1F3F6),
        Surface3 = Rgb(0xE3E8EE),
        Border = Rgb(0xC9D1DB),
        Text = Rgb(0x171B21),
        Muted = Rgb(0x596573),
        Accent = accent,
        Accent2 = Blend(accent, Colors.Black, 0.25),
        AccentHover = Blend(accent, Colors.Black, 0.16),
        AccentSoft = WithAlpha(accent, 0x1F),
        AccentBorder = WithAlpha(accent, 0x59),
        AccentText = EnsureContrast(accent, Rgb(0xFFFFFF), 4.5),
        OnAccent = Luminance(accent) > 0.25 ? Rgb(0x15151A) : Colors.White,
        Success = Rgb(0x1B7F3B),
        Warn = Rgb(0xA66A00),
        Danger = Rgb(0xC42B1C),
        DangerSoft = WithAlpha(Rgb(0xC42B1C), 0x18),
        DangerBorder = WithAlpha(Rgb(0xC42B1C), 0x52),
        Hairline = WithAlpha(Colors.Black, 0x0F),
        ControlBorder = WithAlpha(Colors.Black, 0x24),
        HoverBorder = WithAlpha(Colors.Black, 0x3D),
        Thumb = WithAlpha(Colors.Black, 0x30),
        RowAlt = WithAlpha(Colors.Black, 0x03),
        ChartGrid = WithAlpha(Colors.Black, 0x10)
    };

    /// <summary>Publica la paleta como recursos de aplicación.</summary>
    private static void PushToResources(ThemePalette p)
    {
        var app = Application.Current;
        if (app is null) return;

        var brushes = new Dictionary<string, Color>
        {
            ["BgBrush"] = p.Bg,
            ["SidebarBrush"] = p.Sidebar,
            ["SurfaceBrush"] = p.Surface,
            ["Surface2Brush"] = p.Surface2,
            ["Surface3Brush"] = p.Surface3,
            ["BorderBrushC"] = p.Border,
            ["TextBrush"] = p.Text,
            ["MutedBrush"] = p.Muted,
            ["AccentBrush"] = p.Accent,
            ["Accent2Brush"] = p.Accent2,
            ["AccentHoverBrush"] = p.AccentHover,
            ["AccentSoftBrush"] = p.AccentSoft,
            ["AccentBorderBrush"] = p.AccentBorder,
            ["AccentTextBrush"] = p.AccentText,
            ["OnAccentBrush"] = p.OnAccent,
            ["SuccessBrush"] = p.Success,
            ["WarnBrush"] = p.Warn,
            ["DangerBrush"] = p.Danger,
            ["DangerSoftBrush"] = p.DangerSoft,
            ["DangerBorderBrush"] = p.DangerBorder,
            ["HairlineBrush"] = p.Hairline,
            ["ControlBorderBrush"] = p.ControlBorder,
            ["HoverBorderBrush"] = p.HoverBorder,
            ["ThumbBrush"] = p.Thumb,
            ["RowAltBrush"] = p.RowAlt,
            ["ChartGridBrush"] = p.ChartGrid
        };

        foreach (var (key, color) in brushes)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            app.Resources[key] = brush;
        }

        app.Resources["BgColor"] = p.Bg;
        app.Resources["SurfaceColor"] = p.Surface;
        app.Resources["Surface2Color"] = p.Surface2;
        app.Resources["TextColor"] = p.Text;
        app.Resources["MutedColor"] = p.Muted;
        app.Resources["AccentColor"] = p.Accent;
        app.Resources["AccentAreaColor"] = WithAlpha(p.Accent, 0x42);
        app.Resources["IsLightTheme"] = p.IsLight;
    }

    private static Color Rgb(uint value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    internal static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    internal static Color Blend(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));
    }

    internal static Color Darken(Color color, double amount) => Blend(color, Colors.Black, amount);

    /// <summary>Luminancia relativa WCAG (0 = negro, 1 = blanco).</summary>
    internal static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    internal static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Oscurece el color lo justo para que alcance el contraste pedido sobre el fondo.</summary>
    internal static Color EnsureContrast(Color color, Color background, double ratio)
    {
        if (Contrast(color, background) >= ratio) return color;
        var result = color;
        for (int i = 1; i <= 10; i++)
        {
            result = Darken(color, i * 0.09);
            if (Contrast(result, background) >= ratio) return result;
        }
        return result;
    }
}
