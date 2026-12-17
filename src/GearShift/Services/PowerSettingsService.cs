using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

// Ajusta opciones puntuales del plan de energía activo (USB, PCIe ASPM) usando powercfg
// y guarda el valor AC original para poder revertir sin adivinar.
public static class PowerSettingsService
{
    private static readonly Regex GuidRegex = new(
        @"[0-9a-fA-F]{8}-([0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}",
        RegexOptions.Compiled);

    private static readonly Regex HexIndexRegex = new(
        @":\s*0x([0-9a-fA-F]+)",
        RegexOptions.Compiled);

    private sealed record PowerSettingBackup(string SchemeGuid, uint OriginalAcValue);

    private static string BackupPathFor(string tweakId)
        => Path.Combine(AppDataPaths.SharedDirectory, $"power-tweak-{tweakId}.json");

    public static bool HasRestoreData(string tweakId)
    {
        try
        {
            var path = BackupPathFor(tweakId);
            if (!File.Exists(path)) return false;
            var backup = JsonSerializer.Deserialize<PowerSettingBackup>(File.ReadAllText(path));
            return backup is not null && !string.IsNullOrWhiteSpace(backup.SchemeGuid);
        }
        catch { return false; }
    }

    public static bool? DetectAcZero(string subgroupGuid, string settingGuid)
    {
        var scheme = GetActiveSchemeGuid();
        if (scheme is null) return null;
        var val = QueryAcIndex(scheme, subgroupGuid, settingGuid);
        return val.HasValue ? val.Value == 0 : null;
    }

    public static (bool ok, string msg) ApplyAcZero(string tweakId, string subgroupGuid, string settingGuid, string label)
    {
        label = L.Tr(label);
        var scheme = GetActiveSchemeGuid();
        if (scheme is null)
            return (false, L.Tr("No se pudo detectar el plan de energía activo para {0}.", label));

        var current = QueryAcIndex(scheme, subgroupGuid, settingGuid);
        if (!current.HasValue)
            return (false, L.Tr("No se pudo leer el estado actual de {0} en el plan activo.", label));

        var backupPath = BackupPathFor(tweakId);
        var hadBackup = File.Exists(backupPath);

        // Si ya está a 0, no hay nada que hacer. Si había respaldo, se queda como estaba.
        if (current.Value == 0)
        {
            return hadBackup
                ? (true, L.Tr("{0} ya estaba desactivado en corriente alterna (AC).", label))
                : (true, L.Tr("{0} ya estaba desactivado; no se creó un respaldo porque no hubo cambios.", label));
        }

        if (hadBackup)
        {
            // No pisamos el respaldo: reaplicar no debe convertir el valor original en 0.
            try
            {
                var existing = JsonSerializer.Deserialize<PowerSettingBackup>(File.ReadAllText(backupPath));
                if (existing is null || string.IsNullOrWhiteSpace(existing.SchemeGuid))
                    return (false, L.Tr("El respaldo de {0} no es válido; no se cambió nada.", label));
            }
            catch (Exception ex)
            {
                return (false, L.Tr("No se pudo leer el respaldo de {0}: {1}", label, ex.Message));
            }
        }
        else
        {
            try
            {
                var dir = Path.GetDirectoryName(backupPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(backupPath, JsonSerializer.Serialize(new PowerSettingBackup(scheme, current.Value)));
            }
            catch (Exception ex)
            {
                return (false, L.Tr("No se pudo guardar el respaldo de {0}: {1}", label, ex.Message));
            }
        }

        var setRes = ShellRunner.Run("powercfg", $"/setacvalueindex {scheme} {subgroupGuid} {settingGuid} 0");
        if (!setRes.ok)
        {
            // No se escribió nada: si el respaldo es nuevo, no debe quedar como si hubiera cambio.
            if (!hadBackup) { try { File.Delete(backupPath); } catch { } }
            return (false, L.Tr("No se pudo desactivar {0} en corriente alterna: {1}", label, setRes.msg));
        }

        ShellRunner.Run("powercfg", $"/setactive {scheme}");

        if (DetectAcZero(subgroupGuid, settingGuid) != true)
        {
            // Windows no confirmó el cambio. Volvemos al valor de antes y, si era un respaldo
            // nuevo, lo borramos.
            var rollback = ShellRunner.Run("powercfg", $"/setacvalueindex {scheme} {subgroupGuid} {settingGuid} {current.Value}");
            ShellRunner.Run("powercfg", $"/setactive {scheme}");
            if (rollback.ok)
            {
                if (!hadBackup) { try { File.Delete(backupPath); } catch { } }
                return (false, L.Tr("Windows no confirmó el cambio en {0}. Se recuperó el valor anterior.", label));
            }
            return (false, L.Tr("Windows no confirmó el cambio en {0}. El respaldo se conserva para reintentar la reversión.", label));
        }

        return (true, L.Tr("{0} desactivado en corriente alterna (AC).", label));
    }

    public static (bool ok, string msg) RestoreAc(string tweakId, string subgroupGuid, string settingGuid, string label)
    {
        label = L.Tr(label);
        var path = BackupPathFor(tweakId);
        if (!File.Exists(path))
            return (false, L.Tr("No se encontró respaldo previo de {0}.", label));

        PowerSettingBackup? backup;
        try
        {
            backup = JsonSerializer.Deserialize<PowerSettingBackup>(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            return (false, L.Tr("El respaldo de {0} no es válido: {1}", label, ex.Message));
        }

        if (backup is null || string.IsNullOrWhiteSpace(backup.SchemeGuid))
            return (false, L.Tr("El respaldo de {0} está incompleto.", label));

        var setRes = ShellRunner.Run("powercfg",
            $"/setacvalueindex {backup.SchemeGuid} {subgroupGuid} {settingGuid} {backup.OriginalAcValue}");
        if (!setRes.ok)
            return (false, L.Tr("No se pudo restaurar {0}: {1}", label, setRes.msg));

        var active = GetActiveSchemeGuid();
        if (string.Equals(active, backup.SchemeGuid, StringComparison.OrdinalIgnoreCase))
            ShellRunner.Run("powercfg", $"/setactive {backup.SchemeGuid}");

        try { File.Delete(path); } catch { }
        return (true, L.Tr("Se restauró la configuración original de {0}.", label));
    }

    /// <summary>Plan de energía activo, compartido con otros servicios que usan powercfg.</summary>
    public static string? GetActiveSchemeGuid()
    {
        var r = ShellRunner.Run("powercfg", "/getactivescheme");
        if (!r.ok || string.IsNullOrWhiteSpace(r.stdout)) return null;
        var m = GuidRegex.Match(r.stdout);
        return m.Success ? m.Value : null;
    }

    /// <summary>
    /// Índice AC de una opción del plan. Devuelve null si powercfg no la expone.
    /// No se busca el texto «AC»/«CA»: en español Windows escribe «corriente alterna», así que
    /// se usan los dos últimos valores hexadecimales del bloque (AC y, después, DC).
    /// </summary>
    public static uint? QueryAcIndex(string schemeGuid, string subgroupGuid, string settingGuid)
    {
        var r = ShellRunner.Run("powercfg", $"/query {schemeGuid} {subgroupGuid} {settingGuid}");
        if (!r.ok || string.IsNullOrWhiteSpace(r.stdout)) return null;

        var lines = r.stdout.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        var settingStart = Array.FindIndex(lines, line =>
            line.Contains(settingGuid, StringComparison.OrdinalIgnoreCase));
        if (settingStart < 0) return null;

        var values = new List<uint>();
        for (var i = settingStart + 1; i < lines.Length; i++)
        {
            var m = HexIndexRegex.Match(lines[i]);
            if (m.Success && uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out var value))
                values.Add(value);
        }

        if (values.Count == 0) return null;
        return values.Count == 1 ? values[0] : values[^2];
    }
}
