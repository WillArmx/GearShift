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

    /// <summary>Valor AC original de una opción en un plan. Cada respaldo guarda uno por plan.</summary>
    internal sealed record PlanValue(string SchemeGuid, uint OriginalAcValue);

    /// <summary>
    /// Lee los valores originales. Admite los formatos anteriores, que guardaban un solo plan
    /// («OriginalAcValue» o «PreviousAcPercent»). Lanza si el archivo no es válido.
    /// </summary>
    internal static List<PlanValue> LoadPlanValues(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        var result = new List<PlanValue>();
        foreach (var item in root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToArray() : new[] { root })
        {
            // Los respaldos más antiguos de Core Parking no guardaban el plan: se usa el activo.
            var scheme = item.TryGetProperty("SchemeGuid", out var guid) ? guid.GetString() : null;
            var value = item.TryGetProperty("OriginalAcValue", out var original)
                ? original.GetUInt32()
                : item.GetProperty("PreviousAcPercent").GetUInt32();
            result.Add(new PlanValue(string.IsNullOrWhiteSpace(scheme) ? "SCHEME_CURRENT" : scheme, value));
        }
        if (result.Count == 0) throw new JsonException("Respaldo sin planes.");
        return result;
    }

    internal static void SavePlanValues(string path, List<PlanValue> values)
    {
        if (values.Count == 0) { File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(values));
    }

    /// <summary>Añade el valor del plan si aún no se conoce. Devuelve true si la entrada es nueva.</summary>
    internal static bool RememberPlanValue(string path, string scheme, uint value)
    {
        var values = File.Exists(path) ? LoadPlanValues(path) : new List<PlanValue>();
        // Un respaldo antiguo sin plan (SCHEME_CURRENT) puede ser de este mismo: no se añade otro.
        if (values.Any(v => v.SchemeGuid.Equals(scheme, StringComparison.OrdinalIgnoreCase)
            || v.SchemeGuid == "SCHEME_CURRENT")) return false;
        values.Add(new PlanValue(scheme, value));
        SavePlanValues(path, values);
        return true;
    }

    internal static void ForgetPlanValue(string path, string scheme)
    {
        try
        {
            var values = LoadPlanValues(path);
            values.RemoveAll(v => v.SchemeGuid.Equals(scheme, StringComparison.OrdinalIgnoreCase));
            SavePlanValues(path, values);
        }
        catch { }
    }

    /// <summary>
    /// Devuelve cada plan a su valor. Un plan que ya no existe se da por resuelto; los que
    /// fallan se conservan en el respaldo. Mensaje vacío si todo se restauró.
    /// </summary>
    internal static string RestorePlanValues(string path, string subgroupGuid, string settingGuid)
    {
        var pending = new List<PlanValue>();
        var error = "";
        foreach (var plan in LoadPlanValues(path))
        {
            var result = ShellRunner.Run("powercfg",
                $"/setacvalueindex {plan.SchemeGuid} {subgroupGuid} {settingGuid} {plan.OriginalAcValue}");
            if (result.ok || !QueryAcIndex(plan.SchemeGuid, subgroupGuid, settingGuid).HasValue) continue;
            pending.Add(plan);
            error = string.IsNullOrWhiteSpace(result.msg) ? "powercfg" : result.msg;
        }
        ShellRunner.Run("powercfg", "/setactive SCHEME_CURRENT");
        SavePlanValues(path, pending);
        return error;
    }

    private static string BackupPathFor(string tweakId)
        => Path.Combine(AppDataPaths.SharedDirectory, $"power-tweak-{tweakId}.json");

    public static bool HasRestoreData(string tweakId)
    {
        try
        {
            var path = BackupPathFor(tweakId);
            return File.Exists(path) && LoadPlanValues(path).Count > 0;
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

        // No pisamos el valor original de un plan ya guardado; un plan nuevo se añade al respaldo.
        bool newPlan;
        try { newPlan = RememberPlanValue(backupPath, scheme, current.Value); }
        catch (Exception ex)
        {
            return (false, hadBackup
                ? L.Tr("No se pudo leer el respaldo de {0}: {1}", label, ex.Message)
                : L.Tr("No se pudo guardar el respaldo de {0}: {1}", label, ex.Message));
        }

        var setRes = ShellRunner.Run("powercfg", $"/setacvalueindex {scheme} {subgroupGuid} {settingGuid} 0");
        if (!setRes.ok)
        {
            // No se escribió nada: si el respaldo es nuevo, no debe quedar como si hubiera cambio.
            if (newPlan) ForgetPlanValue(backupPath, scheme);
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
                if (newPlan) ForgetPlanValue(backupPath, scheme);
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

        string error;
        try { error = RestorePlanValues(path, subgroupGuid, settingGuid); }
        catch (Exception ex)
        {
            return (false, L.Tr("El respaldo de {0} no es válido: {1}", label, ex.Message));
        }
        if (error.Length > 0)
            return (false, L.Tr("No se pudo restaurar {0}: {1}", label, error));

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
