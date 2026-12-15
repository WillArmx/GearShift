using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;
using GearShift.Models;

namespace GearShift.Services;

/// <summary>
/// Lee los programas que arrancan con Windows desde las claves Run y las carpetas de inicio,
/// y los activa o desactiva con el mismo valor que usa el Explorador (StartupApproved).
/// Antes del primer cambio guarda el estado original para poder restaurarlo.
/// </summary>
public sealed class StartupAppsService
{
    private sealed record Location(
        string Source,
        RegistryHive Hive,
        string View,
        string? RunKey,
        string ApprovedKey,
        string? FolderPath,
        bool Machine);

    private sealed class BackupEntry
    {
        /// <summary>Bytes originales en base64. null si el valor no existía.</summary>
        public string? Data { get; set; }
    }

    private sealed class StateFile
    {
        public Dictionary<string, BackupEntry> Items { get; set; } = new();
    }

    // Procesos compartidos por muchas entradas: su memoria no se puede asignar a una app.
    private static readonly HashSet<string> SharedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "rundll32", "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "explorer"
    };

    private readonly Dictionary<string, (Location Location, string ValueName)> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public StartupAppsService() => HasBackupState = File.Exists(StatePath);

    private static string StatePath => Path.Combine(AppDataPaths.UserDirectory, "startup-state.json");

    /// <summary>Hay cambios guardados que se pueden restaurar.</summary>
    public bool HasBackupState { get; private set; }

    private static IEnumerable<Location> Locations()
    {
        yield return new("Usuario", RegistryHive.CurrentUser, "64",
            @"Software\Microsoft\Windows\CurrentVersion\Run",
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", null, false);

        // HKCU\Software\Microsoft\Windows\CurrentVersion\Run es compartida entre 32 y 64
        // bits; no existe una ubicación WOW6432Node separada para el usuario. La entrada
        // "Usuario · 32 bits" anterior apuntaba a una clave que Windows no usa.

        yield return new("Equipo", RegistryHive.LocalMachine, "64",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", null, true);

        yield return new("Equipo · 32 bits", RegistryHive.LocalMachine, "64",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32", null, true);

        yield return new("Carpeta de inicio", RegistryHive.CurrentUser, "64", null,
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), false);

        yield return new("Carpeta de inicio · equipo", RegistryHive.LocalMachine, "64", null,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true);
    }

    /// <summary>Lee todas las entradas y estima el impacto con la memoria de cada proceso.</summary>
    public List<StartupApp> Scan()
    {
        var apps = new List<StartupApp>();
        lock (_gate) _entries.Clear();

        var running = MeasureRunningProcesses();

        foreach (var location in Locations())
        {
            if (location.FolderPath is not null) ScanFolder(location, apps, running);
            else ScanRegistry(location, apps, running);
        }

        return apps
            .OrderByDescending(app => app.IsEnabled)
            .ThenByDescending(app => app.IsRunning)
            .ThenBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private void ScanRegistry(Location location, List<StartupApp> apps, Dictionary<string, long> running)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryHelper.GetView(location.View));
            using var run = baseKey.OpenSubKey(location.RunKey!);
            if (run is null) return;

            foreach (var name in run.GetValueNames())
            {
                var command = run.GetValue(name)?.ToString();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(command)) continue;
                apps.Add(Build(location, name, command, running));
            }
        }
        catch { }
    }

    private void ScanFolder(Location location, List<StartupApp> apps, Dictionary<string, long> running)
    {
        try
        {
            if (!Directory.Exists(location.FolderPath)) return;
            foreach (var file in Directory.EnumerateFiles(location.FolderPath!))
            {
                var name = Path.GetFileName(file);
                // desktop.ini describe la carpeta; no se ejecuta al iniciar sesión.
                if (string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                apps.Add(Build(location, name, file, running));
            }
        }
        catch { }
    }

    private StartupApp Build(Location location, string valueName, string command, Dictionary<string, long> running)
    {
        var id = $"{location.Hive}|{location.ApprovedKey}|{valueName}".ToLowerInvariant();
        lock (_gate) _entries[id] = (location, valueName);

        var enabled = ReadEnabled(location, valueName) ?? false;
        var executable = ExecutableName(command);
        var memory = 0L;
        if (!string.IsNullOrEmpty(executable) && !SharedHosts.Contains(executable)
            && running.TryGetValue(executable, out var measured))
            memory = measured;

        var app = new StartupApp
        {
            Id = id,
            Name = Path.GetFileNameWithoutExtension(valueName),
            Command = command,
            Source = location.Source,
            IsRunning = memory > 0,
            MemoryMb = memory,
            ImpactText = memory <= 0
                ? "Sin datos"
                : memory >= 250 ? $"Alto · {memory:N0} MB"
                : memory >= 80 ? $"Medio · {memory:N0} MB"
                : $"Bajo · {memory:N0} MB"
        };
        app.IsEnabled = enabled;
        return app;
    }

    /// <summary>Un valor ausente en StartupApproved significa que la entrada está activa.</summary>
    private static bool? ReadEnabled(Location location, string valueName)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryHelper.GetView(location.View));
            using var approved = baseKey.OpenSubKey(location.ApprovedKey);
            if (approved?.GetValue(valueName) is not byte[] data || data.Length == 0) return true;
            return (data[0] & 1) == 0;
        }
        catch { return null; }
    }

    /// <summary>Memoria por nombre de proceso. Los procesos compartidos se excluyen antes de usar el dato.</summary>
    private static Dictionary<string, long> MeasureRunningProcesses()
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var name = process.ProcessName;
                    if (SharedHosts.Contains(name)) continue;
                    long mb;
                    try { mb = process.WorkingSet64 / (1024 * 1024); }
                    catch { continue; }
                    result[name] = result.TryGetValue(name, out var current) ? current + mb : mb;
                }
                catch { }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
        return result;
    }

    /// <summary>Nombre del ejecutable del comando, sin comillas ni argumentos.</summary>
    private static string? ExecutableName(string command)
    {
        var text = command.Trim();
        string path;
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end <= 1) return null;
            path = text[1..end];
        }
        else
        {
            var space = text.IndexOf(' ');
            path = space > 0 ? text[..space] : text;
        }

        // Variables sin expandir (por ejemplo %ProgramFiles%) no se pueden resolver aquí.
        if (path.Contains('%')) return null;
        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>Activa o desactiva la entrada. El cambio se aplica al próximo inicio de sesión.</summary>
    public (bool Ok, string Message) SetEnabled(StartupApp app, bool enabled)
    {
        if (!_entries.TryGetValue(app.Id, out var entry))
            return (false, "No se encontró esa entrada. Pulsa Actualizar y vuelve a intentarlo.");

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(entry.Location.Hive, RegistryHelper.GetView(entry.Location.View));
            using var approved = baseKey.CreateSubKey(entry.Location.ApprovedKey, true);
            if (approved is null) return (false, "No se pudo abrir el estado de inicio de Windows.");

            var original = approved.GetValue(entry.ValueName) as byte[];
            if (!SaveOriginalState(app.Id, original))
                return (false, "No se pudo guardar el estado original; no se cambió nada.");

            var data = original is { Length: >= 12 } ? (byte[])original.Clone() : new byte[12];
            data[0] = (byte)(enabled ? 2 : 3);
            for (var i = 4; i < 12; i++) data[i] = 0;
            approved.SetValue(entry.ValueName, data, RegistryValueKind.Binary);
            HasBackupState = true;

            return (true, enabled
                ? "Se volverá a abrir al iniciar sesión."
                : "Desactivado. El cambio se aplica al próximo inicio de sesión.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Se necesitan permisos de administrador para esta entrada.");
        }
        catch (SecurityException)
        {
            return (false, "Se necesitan permisos de administrador para esta entrada.");
        }
        catch (Exception ex)
        {
            return (false, "No se pudo cambiar el estado: " + ex.Message);
        }
    }

    /// <summary>Devuelve todas las entradas tocadas a su estado original.</summary>
    public (bool Ok, int Restored, string Message) RestoreAll()
    {
        StateFile state;
        try
        {
            if (!File.Exists(StatePath))
                return (false, 0, "No hay cambios de inicio que restaurar.");
            state = JsonSerializer.Deserialize<StateFile>(File.ReadAllText(StatePath)) ?? new StateFile();
        }
        catch (Exception ex)
        {
            return (false, 0, "No se pudo leer el estado guardado: " + ex.Message);
        }

        var restored = 0;
        var failed = 0;
        foreach (var (id, backup) in state.Items)
        {
            var parts = id.Split('|', 3);
            if (parts.Length != 3) { failed++; continue; }
            if (!Enum.TryParse<RegistryHive>(parts[0], true, out var hive)) { failed++; continue; }

            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var approved = baseKey.OpenSubKey(parts[1], true);
                if (approved is null) { failed++; continue; }

                if (backup.Data is null) approved.DeleteValue(parts[2], false);
                else approved.SetValue(parts[2], Convert.FromBase64String(backup.Data), RegistryValueKind.Binary);
                restored++;
            }
            catch { failed++; }
        }

        if (failed == 0)
        {
            try { File.Delete(StatePath); } catch { }
            HasBackupState = false;
        }

        var message = failed == 0
            ? $"Se restauraron {restored} entradas de inicio."
            : $"Se restauraron {restored} entradas; {failed} no se pudieron restablecer.";
        return (failed == 0, restored, message);
    }

    private bool SaveOriginalState(string id, byte[]? original)
    {
        try
        {
            var state = File.Exists(StatePath)
                ? JsonSerializer.Deserialize<StateFile>(File.ReadAllText(StatePath)) ?? new StateFile()
                : new StateFile();

            if (state.Items.ContainsKey(id)) return true;
            state.Items[id] = new BackupEntry
            {
                Data = original is null ? null : Convert.ToBase64String(original)
            };

            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            var temporary = StatePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, StatePath, true);
            return true;
        }
        catch { return false; }
    }
}
