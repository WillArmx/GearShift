using System.Collections.Generic;
using System.ComponentModel;
using GearShift.Services;

namespace GearShift.Models;

public sealed class ShortcutInfo : INotifyPropertyChanged
{
    private readonly string _actionSource;
    private readonly string _keys;

    public string Keys => _keys;
    public string Action => LocalizationService.Tr(_actionSource);

    public ShortcutInfo(string keys, string action)
    {
        _keys = keys;
        _actionSource = action;
        LocalizationService.LanguageChanged += (_, _) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Action)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public static class Shortcuts
{
    public static IReadOnlyList<ShortcutInfo> All { get; } = new[]
    {
        new ShortcutInfo("Ctrl + 1 . 7", "Cambiar de sección"),
        new ShortcutInfo("Ctrl + F", "Buscar en la sección actual"),
        new ShortcutInfo("F5", "Actualizar los datos de la sección"),
        new ShortcutInfo("Ctrl + L", "Abrir el registro de actividad"),
        new ShortcutInfo("Esc", "Limpiar la búsqueda activa"),
        new ShortcutInfo("F1", "Ver esta ayuda"),
        new ShortcutInfo("Ctrl + M", "Minimizar la ventana")
    };
}
