using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed class GameLibraryFolder
{
    public string Platform { get; init; } = "";
    public string Path { get; init; } = "";
    public bool IsExcludedInDefender { get; set; }
}

public sealed record StorageAndDisplayStatus(
    bool IsMpoDisabled,
    bool HasNvmeDrive,
    bool IsWindows11,
    string DirectStorageSummary,
    string CoreParkingSummary)
{
    public string MpoButtonLabel => IsMpoDisabled
        ? LocalizationService.Tr("MPO: Desactivado (reinicio)")
        : LocalizationService.Tr("MPO: Activo (predeterminado)");
}

// Exclusiones reversibles de Windows Defender para bibliotecas de juegos,
// estado de Multi-Plane Overlay (MPO), DirectStorage/BypassIO y Core Parking.
public static class DefenderAndStorageService
{
    // Unknown cubre el caso sin permisos o sin salida utilizable: preferimos no
    // afirmar que BypassIO está bloqueado cuando en realidad no se pudo consultar.
    private enum BypassIoSupport { Unknown, Full, Limited }

    private const string DwmKey = @"SOFTWARE\Microsoft\Windows\DWM";
    private const string SubProc = "54533251-82be-4824-96c1-47b60b740d00";
    private const string CpMinCores = "0cc5b647-c1df-4637-891a-dec35c318583";

    private static string CoreParkingBackupFile => Path.Combine(AppDataPaths.SharedDirectory, "core-parking-backup.json");
    private static string DefenderBackupFile => Path.Combine(AppDataPaths.SharedDirectory, "defender-exclusions.json");
    private static string MpoBackupFile => Path.Combine(AppDataPaths.SharedDirectory, "mpo-backup.json");

    public static List<GameLibraryFolder> DetectGameFolders()
    {
        var candidates = new List<(string Platform, string Path)>();

        void AddIfExists(string platform, string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path) &&
                !candidates.Any(c => c.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add((platform, path));
            }
        }

        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        AddIfExists("Steam", Path.Combine(pf86, "Steam", "steamapps", "common"));

        var vdfPath = Path.Combine(pf86, "Steam", "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            try
            {
                var content = File.ReadAllText(vdfPath);
                foreach (Match m in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                {
                    var lib = m.Groups[1].Value.Replace("\\\\", "\\");
                    AddIfExists("Steam", Path.Combine(lib, "steamapps", "common"));
                }
            }
            catch { }
        }

        AddIfExists("Epic Games", Path.Combine(pf, "Epic Games"));
        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        AddIfExists("Riot Games", Path.Combine(systemDrive, "Riot Games"));
        AddIfExists("Xbox Games", Path.Combine(systemDrive, "XboxGames"));
        AddIfExists("Battle.net", Path.Combine(pf86, "Battle.net"));

        var excluded = GetCurrentDefenderExclusions();
        return candidates.Select(c => new GameLibraryFolder
        {
            Platform = c.Platform,
            Path = c.Path,
            IsExcludedInDefender = excluded.Contains(c.Path, StringComparer.OrdinalIgnoreCase)
        }).ToList();
    }

    private static HashSet<string> GetCurrentDefenderExclusions()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var res = ShellRunner.PowerShell("(Get-MpPreference -ErrorAction SilentlyContinue).ExclusionPath");
        if (!res.ok || string.IsNullOrWhiteSpace(res.stdout)) return set;

        foreach (var line in res.stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            set.Add(line.Trim());
        return set;
    }

    public static bool SetDefenderExclusion(string path, bool exclude, out string message)
    {
        // Solo se anota lo que GearShift añade: al deshacer no se retiran exclusiones del usuario.
        if (exclude && !GetCurrentDefenderExclusions().Contains(path))
        {
            try { SaveAddedExclusions(LoadAddedExclusions().Append(path)); }
            catch (Exception ex)
            {
                message = L.Tr("No se pudo anotar la exclusión para poder retirarla después; no se cambió nada: {0}", ex.Message);
                return false;
            }
        }

        var escaped = path.Replace("'", "''");
        var cmd = exclude
            ? $"Add-MpPreference -ExclusionPath '{escaped}'"
            : $"Remove-MpPreference -ExclusionPath '{escaped}'";
        var res = ShellRunner.PowerShell(cmd);
        message = res.ok
            ? (exclude ? L.Tr("Exclusión añadida en Defender: {0}", path) : L.Tr("Exclusión retirada de Defender: {0}", path))
            : (string.IsNullOrWhiteSpace(res.msg) ? L.Tr("No se pudo modificar Windows Defender.") : res.msg);
        if (res.ok && !exclude)
            try { SaveAddedExclusions(LoadAddedExclusions().Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase))); } catch { }
        return res.ok;
    }

    private static List<string> LoadAddedExclusions() => File.Exists(DefenderBackupFile)
        ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(DefenderBackupFile)) ?? new()
        : new();

    private static void SaveAddedExclusions(IEnumerable<string> paths)
    {
        var list = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) { File.Delete(DefenderBackupFile); return; }
        Directory.CreateDirectory(AppDataPaths.SharedDirectory);
        File.WriteAllText(DefenderBackupFile, JsonSerializer.Serialize(list));
    }

    /// <summary>Hay cambios de esta página o del perfil global NVIDIA que se pueden deshacer.</summary>
    public static bool HasStoredChanges => File.Exists(MpoBackupFile) || File.Exists(CoreParkingBackupFile)
        || File.Exists(DefenderBackupFile) || NvApiDrsService.HasPreviousBackup;

    /// <summary>
    /// Deshace MPO, Core Parking, las exclusiones añadidas a Defender y el perfil global NVIDIA.
    /// Los usan «Deshacer todo» y la desinstalación completa; un fallo conserva su respaldo.
    /// Con otro antivirus activo Defender no admite cambios: esas exclusiones no son un fallo que
    /// se arregle reintentando y se devuelven aparte para avisar al usuario.
    /// </summary>
    public static (int Restored, int Failed, List<string> ExclusionsLeft) RestoreAllStored(Action<string>? log = null)
    {
        var restored = 0;
        var failed = 0;
        var exclusionsLeft = new List<string>();
        bool? defenderRunning = null;
        void Count(bool ok, string message)
        {
            if (ok) restored++; else failed++;
            log?.Invoke("[SISTEMA] " + message);
        }

        if (File.Exists(MpoBackupFile)) Count(SetMpoDisabled(false, out var mpo), mpo);
        if (File.Exists(CoreParkingBackupFile)) Count(RestoreCoreParking(out var parking), parking);
        if (NvApiDrsService.HasPreviousBackup) Count(NvApiDrsService.RestorePreviousBackup(out var nvidia), nvidia);
        try
        {
            foreach (var path in LoadAddedExclusions())
            {
                var removed = SetDefenderExclusion(path, false, out var defender);
                if (removed || (defenderRunning ??= IsDefenderRunning())) { Count(removed, defender); continue; }
                exclusionsLeft.Add(path);
                log?.Invoke("[SISTEMA] Defender está desactivado; la exclusión no se pudo retirar: " + path);
            }
        }
        catch (Exception ex) { Count(false, ex.Message); }
        return (restored, failed, exclusionsLeft);
    }

    /// <summary>true también si no se pudo comprobar: ante la duda, el fallo cuenta como fallo.</summary>
    private static bool IsDefenderRunning()
    {
        var res = ShellRunner.PowerShell("(Get-Service WinDefend -ErrorAction SilentlyContinue).Status -eq 'Running'");
        return !res.ok || !res.stdout.Contains("False", StringComparison.OrdinalIgnoreCase);
    }

    public static StorageAndDisplayStatus GetStatus()
    {
        var mpoDisabled = false;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(DwmKey);
            if (k?.GetValue("OverlayTestMode") is int v && v == 5)
                mpoDisabled = true;
        }
        catch { }

        var isWin11 = Environment.OSVersion.Version.Build >= 22000;
        var hasNvme = false;
        var nvmeName = "";
        var nvmeRes = ShellRunner.PowerShell("Get-PhysicalDisk -ErrorAction SilentlyContinue | Where-Object { $_.BusType -eq 'NVMe' } | Select-Object -First 1 -ExpandProperty FriendlyName");
        if (nvmeRes.ok && !string.IsNullOrWhiteSpace(nvmeRes.stdout))
        {
            hasNvme = true;
            nvmeName = nvmeRes.stdout.Trim();
        }

        var sysDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
        var bypass = BypassIoSupport.Unknown;
        if (isWin11)
        {
            var fs = ShellRunner.Run("fsutil.exe", $"bypassio state {sysDrive}");
            if (fs.ok && !string.IsNullOrWhiteSpace(fs.stdout))
            {
                // fsutil está localizado y "currently supported" también aparece en
                // "not currently supported", así que no sirve como detección. En una
                // ruta totalmente compatible no hay códigos de estado ni drivers que
                // bloqueen; en los estados parcial o bloqueado sí aparecen ambos.
                var limited = fs.stdout.Contains(".sys", StringComparison.OrdinalIgnoreCase)
                    || Regex.IsMatch(fs.stdout, @"\b[1-9]\d{1,3}\b", RegexOptions.CultureInvariant);
                bypass = limited ? BypassIoSupport.Limited : BypassIoSupport.Full;
            }
        }

        var dsSummary = (isWin11, hasNvme, bypass) switch
        {
            (true, true, BypassIoSupport.Full) => L.Tr("DirectStorage + BypassIO activos en {0} ({1})", sysDrive, nvmeName),
            (true, true, BypassIoSupport.Limited) => L.Tr("NVMe detectado ({0}), pero BypassIO está limitado o bloqueado por un filtro o driver", nvmeName),
            (true, true, BypassIoSupport.Unknown) => L.Tr("NVMe detectado ({0}) · BypassIO no se pudo comprobar", nvmeName),
            (false, true, _) => L.Tr("NVMe detectado ({0}) · Windows 10 (DirectStorage sin BypassIO)", nvmeName),
            _ => L.Tr("Sin unidad NVMe detectada para DirectStorage")
        };

        var currentParking = ReadCurrentCoreParking();
        var parkingText = currentParking is { } parking
            ? L.Tr("Core Parking AC actual: {0}% núcleos activos", parking.Percent)
            : L.Tr("Core Parking no disponible en el plan de energía actual");

        return new StorageAndDisplayStatus(
            mpoDisabled,
            hasNvme,
            isWin11,
            dsSummary,
            parkingText);
    }

    public static bool SetMpoDisabled(bool disable, out string message)
    {
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(DwmKey, true);
            if (k is null)
            {
                message = L.Tr("No se pudo abrir la clave DWM.");
                return false;
            }
            if (disable)
            {
                // Se guarda el valor anterior para poder devolverlo exactamente al revertir.
                if (!SaveMpoBackup(k))
                {
                    message = L.Tr("No se pudo guardar el respaldo de MPO; no se cambió nada.");
                    return false;
                }
                k.SetValue("OverlayTestMode", 5, RegistryValueKind.DWord);
                message = L.Tr("MPO desactivado. Es un arreglo para parpadeos o pantalla negra con varios monitores; puede bajar el rendimiento y no sube los FPS. Reinicia para aplicar.");
                return true;
            }

            if (!RestoreMpoBackup(k))
            {
                message = L.Tr("No se pudo leer el respaldo de MPO. No se cambió nada.");
                return false;
            }
            message = L.Tr("MPO restaurado al valor que tenía el equipo (reinicia para aplicar).");
            return true;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    /// <summary>Guarda el OverlayTestMode original solo la primera vez; las demás no lo pisan.</summary>
    private static bool SaveMpoBackup(RegistryKey dwmKey)
    {
        if (File.Exists(MpoBackupFile))
        {
            try
            {
                // Un respaldo ilegible no se pisa: sin él no se podría restaurar MPO.
                return JsonSerializer.Deserialize<MpoBackup>(File.ReadAllText(MpoBackupFile)) is not null;
            }
            catch { return false; }
        }

        var value = dwmKey.GetValue("OverlayTestMode");
        var backup = new MpoBackup(HadValue: value is int, Value: value is int number ? number : 0);
        try
        {
            Directory.CreateDirectory(AppDataPaths.SharedDirectory);
            File.WriteAllText(MpoBackupFile, JsonSerializer.Serialize(backup));
            return true;
        }
        catch { return false; }
    }

    /// <summary>Devuelve el valor original. Sin respaldo, borra el valor que escribió GearShift.</summary>
    private static bool RestoreMpoBackup(RegistryKey dwmKey)
    {
        if (!File.Exists(MpoBackupFile))
        {
            dwmKey.DeleteValue("OverlayTestMode", false);
            return true;
        }

        try
        {
            var backup = JsonSerializer.Deserialize<MpoBackup>(File.ReadAllText(MpoBackupFile));
            if (backup is null) return false;

            if (backup.HadValue)
                dwmKey.SetValue("OverlayTestMode", backup.Value, RegistryValueKind.DWord);
            else
                dwmKey.DeleteValue("OverlayTestMode", false);

            File.Delete(MpoBackupFile);
            return true;
        }
        catch { return false; }
    }

    private sealed record MpoBackup(bool HadValue, int Value);

    public static bool SetCoreParkingMinCoresPercent(int percent, out string message)
    {
        var clamped = Math.Clamp(percent, 5, 100);

        // Sin valor actual no hay reversión posible: no se aplica ningún cambio.
        // Se guarda el valor original de cada plan de energía; si el usuario cambia de plan
        // después, la reversión debe escribir en el plan correcto y no en el activo.
        var prev = ReadCurrentCoreParking();
        if (prev is not { } snapshot)
        {
            message = L.Tr("Este plan de energía no expone Core Parking; no se aplicó ningún cambio.");
            return false;
        }

        try
        {
            PowerSettingsService.RememberPlanValue(CoreParkingBackupFile, snapshot.Scheme, (uint)snapshot.Percent);
        }
        catch (Exception ex)
        {
            message = L.Tr("No se pudo guardar el respaldo de Core Parking, así que no se cambió nada: {0}", ex.Message);
            return false;
        }

        var r1 = ShellRunner.Run("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT {SubProc} {CpMinCores} {clamped}");
        var r2 = ShellRunner.Run("powercfg.exe", "/setactive SCHEME_CURRENT");
        var ok = r1.ok && r2.ok;
        message = ok
            ? L.Tr("Core Parking (mínimo núcleos activos AC) fijado en {0}%.", clamped)
            : L.Tr("No se pudo actualizar Core Parking con powercfg.");
        return ok;
    }

    public static bool RestoreCoreParking(out string message)
    {
        if (!File.Exists(CoreParkingBackupFile))
        {
            message = L.Tr("No hay respaldo previo de Core Parking.");
            return false;
        }
        try
        {
            var prev = PowerSettingsService.LoadPlanValues(CoreParkingBackupFile)[0].OriginalAcValue;
            if (PowerSettingsService.RestorePlanValues(CoreParkingBackupFile, SubProc, CpMinCores).Length == 0)
            {
                message = L.Tr("Core Parking AC restaurado a su valor original ({0}%).", prev);
                return true;
            }
            message = L.Tr("No se pudo restaurar Core Parking con powercfg.");
            return false;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    private static (string Scheme, int Percent)? ReadCurrentCoreParking()
    {
        // Misma lectura de powercfg que los ajustes AC del catálogo: una sola implementación
        // entiende los textos en español, inglés y otros idiomas de Windows.
        var scheme = PowerSettingsService.GetActiveSchemeGuid();
        if (scheme is null) return null;
        var value = PowerSettingsService.QueryAcIndex(scheme, SubProc, CpMinCores);
        return value.HasValue ? (scheme, (int)Math.Min(value.Value, 100u)) : null;
    }
}
