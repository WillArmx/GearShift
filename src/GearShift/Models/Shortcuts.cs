using System.Collections.Generic;

namespace GearShift.Models;

public sealed record ShortcutInfo(string Keys, string Action);

public static class Shortcuts
{
    public static IReadOnlyList<ShortcutInfo> All { get; } = new[]
    {
        new ShortcutInfo("Ctrl + 1 … 9, Ctrl + 0", "Cambiar de sección"),
        new ShortcutInfo("Ctrl + F", "Buscar en la sección actual"),
        new ShortcutInfo("F5", "Actualizar los datos de la sección"),
        new ShortcutInfo("Ctrl + L", "Abrir el registro de actividad"),
        new ShortcutInfo("Esc", "Limpiar la búsqueda activa"),
        new ShortcutInfo("F1", "Ver esta ayuda"),
        new ShortcutInfo("Ctrl + M", "Minimizar la ventana")
    };
}
