using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GearShift.Services;

public sealed record BackupImportResult(int Imported, int Existing, int Invalid, string? Error);

/// <summary>
/// Copia respaldos desde una carpeta elegida por el usuario a la carpeta de datos actual.
/// Sirve al pasar de la entrega portátil a la instalada: solo añade archivos que faltan y
/// nunca sobrescribe los que ya existen.
/// </summary>
public static class BackupImportService
{
    private const int MaxFileBytes = 8 * 1024 * 1024;

    private static readonly HashSet<string> ExactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "gpu-backup.json",
        "gpu-msi-backup.json",
        "nic-advanced-backup.json",
        "nvdrs-backup.json",
        "irq-backups.json",
        "rss-backups.json",
        "scheduled-task-backup.json",
        "maintenance-task-backup.json",
        "tcp-latency-backup.json",
        "usb-input-power-backup.json",
        "core-parking-backup.json",
        "mpo-backup.json",
        "state.json"
    };

    private const string StateFileName = "state.json";

    /// <summary>
    /// Importa los respaldos reconocidos de <paramref name="sourceDirectory"/>.
    /// <paramref name="targetDirectory"/> existe para las pruebas; en la app se usa la carpeta actual.
    /// </summary>
    public static BackupImportResult ImportFrom(string sourceDirectory, string? targetDirectory = null)
    {
        var target = targetDirectory ?? AppDataPaths.SharedDirectory;
        try
        {
            if (!Directory.Exists(sourceDirectory))
                return new(0, 0, 0, "La carpeta elegida no existe.");
            if (string.Equals(Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase))
                return new(0, 0, 0, "La carpeta elegida ya es la carpeta de datos actual.");

            Directory.CreateDirectory(target);

            var imported = 0;
            var existing = 0;
            var invalid = 0;
            foreach (var file in Directory.EnumerateFiles(sourceDirectory))
            {
                var name = Path.GetFileName(file);
                if (!IsBackupFile(name)) continue;

                var destination = Path.Combine(target, name);
                var isState = string.Equals(name, StateFileName, StringComparison.OrdinalIgnoreCase);
                if (!isState && File.Exists(destination))
                {
                    existing++;
                    continue;
                }

                byte[] bytes;
                try { bytes = File.ReadAllBytes(file); }
                catch { invalid++; continue; }

                if (bytes.Length == 0 || bytes.Length > MaxFileBytes || !IsValidJson(bytes))
                {
                    invalid++;
                    continue;
                }

                try
                {
                    if (isState)
                    {
                        // state.json guarda los respaldos de Registro y el estado de los ajustes.
                        // Si ya existe se fusiona: nunca se pierde lo que ya había.
                        switch (ImportState(bytes, destination))
                        {
                            case StateImport.Imported: imported++; break;
                            case StateImport.Existing: existing++; break;
                            default: invalid++; break;
                        }
                        continue;
                    }

                    File.WriteAllBytes(destination, bytes);
                    imported++;
                }
                catch { invalid++; }
            }

            return new(imported, existing, invalid, null);
        }
        catch (Exception ex)
        {
            return new(0, 0, 0, ex.Message);
        }
    }

    private static bool IsBackupFile(string name) =>
        ExactNames.Contains(name)
        || (name.StartsWith("gpu-backup-", StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        || (name.StartsWith("power-tweak-", StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

    private enum StateImport { Failed, Imported, Existing }

    private static StateImport ImportState(byte[] incomingBytes, string destination)
    {
        var incoming = JsonSerializer.Deserialize<BackupService.StateData>(incomingBytes);
        if (incoming is null) return StateImport.Failed;

        if (!File.Exists(destination))
        {
            File.WriteAllBytes(destination, incomingBytes);
            return StateImport.Imported;
        }

        BackupService.StateData? current;
        try { current = JsonSerializer.Deserialize<BackupService.StateData>(File.ReadAllText(destination)); }
        catch { return StateImport.Failed; }
        if (current is null) return StateImport.Failed;

        var before = Count(current);
        foreach (var entry in incoming.Registry)
        {
            if (current.Registry.Any(existing => RegistryKeyOf(existing) == RegistryKeyOf(entry))) continue;
            current.Registry.Add(entry);
        }
        foreach (var (id, applied) in incoming.Tweaks) current.Tweaks.TryAdd(id, applied);
        foreach (var (id, scheme) in incoming.PowerPlans) current.PowerPlans.TryAdd(id, scheme);

        if (Count(current) == before) return StateImport.Existing;

        var temporary = destination + ".import.tmp";
        File.WriteAllText(temporary,
            JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, destination, true);
        return StateImport.Imported;
    }

    private static int Count(BackupService.StateData data)
        => data.Registry.Count + data.Tweaks.Count + data.PowerPlans.Count;

    private static string RegistryKeyOf(BackupService.RegistryBackup entry)
        => $"{entry.TweakId}|{entry.Hive}|{entry.View}|{entry.SubKey}|{entry.Name}";

    private static bool IsValidJson(byte[] bytes)
    {
        try
        {
            using var _ = JsonDocument.Parse(bytes);
            return true;
        }
        catch { return false; }
    }
}
