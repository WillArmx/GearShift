using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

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
        ? "MPO: Desactivado (reinicio)"
        : "MPO: Activo (predeterminado)";
}

// Exclusiones reversibles de Windows Defender para bibliotecas de juegos,
// estado de Multi-Plane Overlay (MPO), DirectStorage/BypassIO y Core Parking.
public static class DefenderAndStorageService
{
    private const string DwmKey = @"SOFTWARE\Microsoft\Windows\DWM";
    private const string SubProc = "54533251-82be-4824-96c1-47b60b740d00";
    private const string CpMinCores = "0cc5b647-c1df-4637-891a-dec35c318583";

    private static string CoreParkingBackupFile => Path.Combine(AppDataPaths.SharedDirectory, "core-parking-backup.json");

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
        AddIfExists("Riot Games", @"C:\Riot Games");
        AddIfExists("Xbox Games", @"C:\XboxGames");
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
        var escaped = path.Replace("'", "''");
        var cmd = exclude
            ? $"Add-MpPreference -ExclusionPath '{escaped}'"
            : $"Remove-MpPreference -ExclusionPath '{escaped}'";
        var res = ShellRunner.PowerShell(cmd);
        message = res.ok
            ? (exclude ? $"Exclusión añadida en Defender: {path}" : $"Exclusión retirada de Defender: {path}")
            : (string.IsNullOrWhiteSpace(res.msg) ? "No se pudo modificar Windows Defender." : res.msg);
        return res.ok;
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
        var bypassSupported = false;
        if (isWin11)
        {
            var fs = ShellRunner.Run("fsutil.exe", $"bypassio state {sysDrive}");
            if (fs.ok && fs.stdout.Contains("currently supported", StringComparison.OrdinalIgnoreCase))
                bypassSupported = true;
        }

        var dsSummary = (isWin11, hasNvme, bypassSupported) switch
        {
            (true, true, true) => $"DirectStorage + BypassIO activos en {sysDrive} ({nvmeName})",
            (true, true, false) => $"NVMe detectado ({nvmeName}), pero BypassIO bloqueado por filtro o driver",
            (false, true, _) => $"NVMe detectado ({nvmeName}) · Windows 10 (DirectStorage sin BypassIO)",
            _ => "Sin unidad NVMe detectada para DirectStorage"
        };

        var currentParking = ReadCurrentCoreParkingAcPercent();
        var parkingText = currentParking.HasValue
            ? $"Core Parking AC actual: {currentParking.Value}% núcleos activos"
            : "Core Parking configurable vía powercfg";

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
                message = "No se pudo abrir la clave DWM.";
                return false;
            }
            if (disable)
                k.SetValue("OverlayTestMode", 5, RegistryValueKind.DWord);
            else
                k.DeleteValue("OverlayTestMode", false);

            message = disable
                ? "MPO (Multi-Plane Overlay) desactivado. Reinicia para aplicar."
                : "MPO restaurado al valor predeterminado de Windows (reinicia para aplicar).";
            return true;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    public static bool SetCoreParkingMinCoresPercent(int percent, out string message)
    {
        var clamped = Math.Clamp(percent, 5, 100);

        if (!File.Exists(CoreParkingBackupFile))
        {
            var prev = ReadCurrentCoreParkingAcPercent();
            if (prev.HasValue)
            {
                try
                {
                    Directory.CreateDirectory(AppDataPaths.SharedDirectory);
                    File.WriteAllText(CoreParkingBackupFile, JsonSerializer.Serialize(new { PreviousAcPercent = prev.Value }));
                }
                catch { }
            }
        }

        var r1 = ShellRunner.Run("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT {SubProc} {CpMinCores} {clamped}");
        var r2 = ShellRunner.Run("powercfg.exe", "/setactive SCHEME_CURRENT");
        var ok = r1.ok && r2.ok;
        message = ok
            ? $"Core Parking (mínimo núcleos activos AC) fijado en {clamped}%."
            : "No se pudo actualizar Core Parking con powercfg.";
        return ok;
    }

    public static bool RestoreCoreParking(out string message)
    {
        if (!File.Exists(CoreParkingBackupFile))
        {
            message = "No hay respaldo previo de Core Parking.";
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(CoreParkingBackupFile));
            var prev = doc.RootElement.GetProperty("PreviousAcPercent").GetInt32();
            var r1 = ShellRunner.Run("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT {SubProc} {CpMinCores} {Math.Clamp(prev, 0, 100)}");
            var r2 = ShellRunner.Run("powercfg.exe", "/setactive SCHEME_CURRENT");
            if (r1.ok && r2.ok)
            {
                File.Delete(CoreParkingBackupFile);
                message = $"Core Parking AC restaurado a su valor original ({prev}%).";
                return true;
            }
            message = "No se pudo restaurar Core Parking con powercfg.";
            return false;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    private static int? ReadCurrentCoreParkingAcPercent()
    {
        var res = ShellRunner.Run("powercfg.exe", $"/query SCHEME_CURRENT {SubProc} {CpMinCores}");
        if (!res.ok || string.IsNullOrWhiteSpace(res.stdout)) return null;
        var m = Regex.Match(res.stdout, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)|Índice de configuración de energía de CA actual:\s*0x([0-9a-fA-F]+)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var hex = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        return int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var val) ? val : null;
    }
}
