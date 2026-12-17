using System;

namespace GearShift.Models;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>Entrada del registro de sesión. El nivel se deduce del texto cuando no se indica.</summary>
public sealed class LogEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public LogLevel Level { get; init; }
    public string Message { get; init; } = "";

    public string TimeText => Timestamp.ToString("HH:mm:ss");
    public string LevelText => Level switch
    {
        LogLevel.Success => "OK",
        LogLevel.Warning => GearShift.Services.LocalizationService.Tr("AVISO"),
        LogLevel.Error => GearShift.Services.LocalizationService.Tr("ERROR"),
        _ => GearShift.Services.LocalizationService.Tr("INFO")
    };

    public string ToText() => $"[{Timestamp:HH:mm:ss}] [{LevelText}] {GearShift.Services.LocalizationService.Tr(Message)}";

    /// <summary>Clasificación heurística para los mensajes que no declaran nivel.</summary>
    public static LogLevel Classify(string message)
    {
        if (Contains(message, "error") || Contains(message, "no se pudo") || Contains(message, "falló")
            || Contains(message, "no se puede") || Contains(message, "incorrecta")
            || Contains(message, "could not") || Contains(message, "failed") || Contains(message, "cannot"))
            return LogLevel.Error;
        if (Contains(message, "omitid") || Contains(message, "advertencia") || Contains(message, "sin respaldo")
            || Contains(message, "cancelad") || Contains(message, "revisa")
            || Contains(message, "warning") || Contains(message, "skipped") || Contains(message, "no backup"))
            return LogLevel.Warning;
        if (Contains(message, "completad") || Contains(message, "aplicad") || Contains(message, "ok")
            || Contains(message, "liberados") || Contains(message, "iniciado") || Contains(message, "detectado")
            || Contains(message, "completed") || Contains(message, "applied") || Contains(message, "started")
            || Contains(message, "detected") || Contains(message, "restored"))
            return LogLevel.Success;
        return LogLevel.Info;

        static bool Contains(string text, string value) =>
            text.Contains(value, StringComparison.OrdinalIgnoreCase);
    }
}
