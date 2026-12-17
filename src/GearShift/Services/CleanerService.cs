using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using GearShift.Models;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed class CleanerService
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pshQueryRbInfo);

    private sealed record CleanTarget(
        string Name,
        string? ProcessName,
        string[] Directories,
        string[] Patterns,
        bool Recursive);

    /// <summary>Previsualiza qué se puede liberar sin borrar nada.</summary>
    public CleanScanResult Scan(AppSettings settings)
    {
        var categories = new List<CleanCategory>();

        foreach (var target in BuildTargets(settings))
        {
            if (target.ProcessName is not null && IsProcessRunning(target.ProcessName))
            {
                categories.Add(new CleanCategory(target.Name, 0, 0, "omitida: proceso abierto"));
                continue;
            }

            var measured = MeasureTarget(target);
            if (measured.bytes == 0 && measured.items == 0) continue;
            categories.Add(new CleanCategory(target.Name, measured.bytes, measured.items));
        }

        if (settings.CleanRecycleBin)
        {
            var recycle = QueryRecycleBin();
            if (recycle.items > 0)
                categories.Add(new CleanCategory("Papelera de reciclaje", recycle.bytes,
                    (int)Math.Min(int.MaxValue, recycle.items), "se vaciará"));
        }

        if (settings.CleanDns)
            categories.Add(new CleanCategory("Caché DNS", 0, 0, "sin tamaño medible"));

        var totalBytes = categories.Sum(category => category.Bytes);
        var totalItems = categories.Sum(category => category.Items);
        return new CleanScanResult(categories, totalBytes, totalItems);
    }

    public CleanResult Clean(AppSettings settings, IReadOnlySet<string>? customGameExecutables = null)
    {
        // Limpiar mientras juegas compite por disco y se nota al cargar texturas o cambiar
        // de zona. Mejor esperar a que cierres.
        var running = Process.GetProcesses();
        try
        {
            var protection = ProcessProtection.Detect(running, customGameExecutables);
            if (protection.GameDetected)
                return new CleanResult(0, 0, L.Tr("Limpieza omitida: hay un juego abierto."), Skipped: true);
            if (protection.DetectionFailed)
                return new CleanResult(0, 0, L.Tr("Limpieza omitida: no se pudo verificar la protección de procesos."), Skipped: true);
        }
        finally
        {
            foreach (var process in running) process.Dispose();
        }

        int items = 0;
        long bytes = 0;
        var details = new List<string>();

        foreach (var target in BuildTargets(settings))
        {
            if (target.ProcessName is not null && IsProcessRunning(target.ProcessName))
            {
                details.Add(L.Tr("{0}: omitida porque el proceso está abierto.", L.Tr(target.Name)));
                continue;
            }

            var beforeItems = items;
            var beforeBytes = bytes;
            foreach (var dir in target.Directories)
            {
                if (target.Recursive)
                    CleanDirectory(dir, ref items, ref bytes);
                else
                    foreach (var pattern in target.Patterns)
                        TryDelete(dir, pattern, ref items, ref bytes);
            }
            details.Add(L.Tr("{0}: {1} elementos ({2}).",
                L.Tr(target.Name), items - beforeItems, CleanResult.FormatBytes(bytes - beforeBytes)));
        }

        if (settings.CleanRecycleBin)
        {
            try
            {
                var before = QueryRecycleBin();
                const uint noConfirmation = 0x00000001;
                const uint noProgressUi = 0x00000002;
                const uint noSound = 0x00000004;
                var result = SHEmptyRecycleBin(IntPtr.Zero, null, noConfirmation | noProgressUi | noSound);
                var after = QueryRecycleBin();
                var freedBytes = Math.Max(0, before.bytes - after.bytes);
                var freedItems = Math.Max(0, before.items - after.items);
                if (IsHResultSuccessful(result))
                {
                    bytes += freedBytes;
                    items += (int)Math.Min(int.MaxValue, freedItems);
                    details.Add(L.Tr("Papelera de reciclaje: {0} elementos ({1}).",
                        freedItems, CleanResult.FormatBytes(freedBytes)));
                }
                else
                {
                    details.Add(L.Tr("No se pudo vaciar la papelera (HRESULT 0x{0:X8}).", result));
                }
            }
            catch (Exception ex)
            {
                details.Add(L.Tr("No se pudo vaciar la papelera: {0}", ex.Message));
            }
        }

        if (settings.CleanDns)
        {
            var result = ShellRunner.Run("ipconfig", "/flushdns");
            details.Add(result.ok ? L.Tr("Caché DNS vaciada.") : L.Tr("No se pudo vaciar la caché DNS."));
        }

        return new CleanResult(items, bytes, string.Join("\n", details));
    }

    /// <summary>
    /// Limpia solo los temporales del sistema con la misma implementación que el Limpiador.
    /// No toca cachés de navegadores, papelera, DNS ni miniaturas.
    /// </summary>
    public CleanResult CleanTempOnly(IReadOnlySet<string>? customGameExecutables = null) => Clean(new AppSettings
    {
        CleanTemp = true,
        CleanBrowserCache = false,
        CleanRecycleBin = false,
        CleanDns = false,
        CleanThumbnails = false,
        CleanCrashDumps = false,
        CleanShaderCache = false,
        CleanAppCaches = false
    }, customGameExecutables);

    private static List<CleanTarget> BuildTargets(AppSettings settings)
    {
        var targets = new List<CleanTarget>();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        if (settings.CleanTemp)
            Add(targets, "Archivos temporales", null,
                Environment.GetEnvironmentVariable("TEMP"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"));

        if (settings.CleanBrowserCache)
        {
            AddChromium(targets, "Caché de Edge", "msedge", Path.Combine(local, @"Microsoft\Edge\User Data"));
            AddChromium(targets, "Caché de Chrome", "chrome", Path.Combine(local, @"Google\Chrome\User Data"));
            AddChromium(targets, "Caché de Brave", "brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"));
            AddFirefox(targets, Path.Combine(local, @"Mozilla\Firefox\Profiles"));
            AddOpera(targets, Path.Combine(roaming, @"Opera Software\Opera Stable"));
        }

        if (settings.CleanThumbnails)
            AddPatterns(targets, "Miniaturas e iconos",
                Path.Combine(local, @"Microsoft\Windows\Explorer"),
                "thumbcache_*.db", "iconcache_*.db");

        if (settings.CleanCrashDumps)
            Add(targets, "Volcados de fallos y WER", null,
                Path.Combine(local, "CrashDumps"),
                Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(local, @"Microsoft\Windows\WER\Temp"),
                Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue"),
                Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive"),
                Path.Combine(programData, @"Microsoft\Windows\WER\Temp"));

        if (settings.CleanShaderCache)
            Add(targets, "Caché de shaders", null,
                Path.Combine(local, "D3DSCache"),
                Path.Combine(local, @"NVIDIA\DXCache"),
                Path.Combine(local, @"NVIDIA\GLCache"),
                Path.Combine(local, @"NVIDIA Corporation\NV_Cache"),
                Path.Combine(local, @"AMD\DxCache"),
                Path.Combine(local, @"AMD\GLCache"),
                Path.Combine(local, @"Intel\ShaderCache"));

        if (settings.CleanAppCaches)
        {
            Add(targets, "Caché de Discord", "discord",
                Path.Combine(roaming, @"discord\Cache"),
                Path.Combine(roaming, @"discord\Code Cache"),
                Path.Combine(roaming, @"discord\GPUCache"));

            Add(targets, "Caché de Teams (clásico)", "teams",
                Path.Combine(roaming, @"Microsoft\Teams\Cache"),
                Path.Combine(roaming, @"Microsoft\Teams\Code Cache"),
                Path.Combine(roaming, @"Microsoft\Teams\GPUCache"));

            Add(targets, "Caché de Spotify", "spotify",
                Path.Combine(local, @"Spotify\Storage"),
                Path.Combine(local, @"Spotify\Browser\Cache"));
        }

        return targets;
    }

    private static void Add(List<CleanTarget> targets, string name, string? processName, params string?[] directories)
    {
        var existing = directories
            .Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            .Select(path => path!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (existing.Length == 0) return;
        targets.Add(new CleanTarget(name, processName, existing, Array.Empty<string>(), true));
    }

    private static void AddPatterns(List<CleanTarget> targets, string name, string directory, params string[] patterns)
    {
        if (!Directory.Exists(directory)) return;
        targets.Add(new CleanTarget(name, null, new[] { directory }, patterns, false));
    }

    private static void AddChromium(List<CleanTarget> targets, string name, string processName, string userData)
    {
        if (!Directory.Exists(userData)) return;

        var profiles = new List<string>();
        var defaultProfile = Path.Combine(userData, "Default");
        if (Directory.Exists(defaultProfile)) profiles.Add(defaultProfile);
        try { profiles.AddRange(Directory.EnumerateDirectories(userData, "Profile *")); }
        catch { }
        if (profiles.Count == 0) return;

        var directories = new List<string>();
        foreach (var profile in profiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            directories.Add(Path.Combine(profile, "Cache"));
            directories.Add(Path.Combine(profile, "Code Cache"));
            directories.Add(Path.Combine(profile, "GPUCache"));
            directories.Add(Path.Combine(profile, "Service Worker", "CacheStorage"));
        }
        directories.Add(Path.Combine(userData, "ShaderCache"));
        directories.Add(Path.Combine(userData, "GrShaderCache"));

        Add(targets, name, processName, directories.ToArray());
    }

    private static void AddFirefox(List<CleanTarget> targets, string profilesRoot)
    {
        if (!Directory.Exists(profilesRoot)) return;
        string[] profiles;
        try { profiles = Directory.GetDirectories(profilesRoot); }
        catch { return; }
        if (profiles.Length == 0) return;

        Add(targets, "Caché de Firefox", "firefox",
            profiles.Select(profile => Path.Combine(profile, "cache2")).ToArray());
    }

    private static void AddOpera(List<CleanTarget> targets, string stableRoot)
    {
        Add(targets, "Caché de Opera", "opera",
            Path.Combine(stableRoot, "Cache"),
            Path.Combine(stableRoot, "Code Cache"),
            Path.Combine(stableRoot, "GPUCache"));
    }

    private static (long bytes, int items) MeasureTarget(CleanTarget target)
    {
        long bytes = 0;
        int items = 0;
        foreach (var dir in target.Directories)
        {
            if (target.Recursive)
            {
                var measured = MeasureDirectory(dir);
                bytes += measured.bytes;
                items += measured.items;
            }
            else
            {
                foreach (var pattern in target.Patterns)
                {
                    var measured = MeasureFiles(dir, pattern);
                    bytes += measured.bytes;
                    items += measured.items;
                }
            }
        }
        return (bytes, items);
    }

    internal static bool IsHResultSuccessful(uint result)
        => (result & 0x80000000) == 0;

    internal static bool IsProcessRunning(string processName)
    {
        var processes = Array.Empty<Process>();
        try
        {
            processes = Process.GetProcessesByName(processName);
            return processes.Length > 0;
        }
        catch { return false; }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static (long bytes, int items) MeasureDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return (0, 0);
        long bytes = 0;
        int items = 0;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return (0, 0);

            foreach (var file in Directory.EnumerateFiles(path))
            {
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    bytes += new FileInfo(file).Length;
                    items++;
                }
                catch { }
            }

            foreach (var dir in Directory.EnumerateDirectories(path))
            {
                var child = MeasureDirectory(dir);
                bytes += child.bytes;
                items += child.items;
            }
        }
        catch { }
        return (bytes, items);
    }

    private static (long bytes, int items) MeasureFiles(string dir, string pattern)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        long bytes = 0;
        int items = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, pattern))
            {
                try
                {
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    bytes += new FileInfo(file).Length;
                    items++;
                }
                catch { }
            }
        }
        catch { }
        return (bytes, items);
    }

    private static (long bytes, long items) QueryRecycleBin()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0
                ? (Math.Max(0, info.i64Size), Math.Max(0, info.i64NumItems))
                : (0, 0);
        }
        catch { return (0, 0); }
    }

    private static void CleanDirectory(string? path, ref int items, ref long bytes)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;

            foreach (var file in Directory.EnumerateFiles(path))
                TryDeleteFile(file, ref items, ref bytes);

            foreach (var dir in Directory.EnumerateDirectories(path))
            {
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                        continue;

                    CleanDirectory(dir, ref items, ref bytes);
                    Directory.Delete(dir, false);
                    items++;
                }
                catch { }
            }
        }
        catch { }
    }

    private static void TryDelete(string dir, string pattern, ref int items, ref long bytes)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, pattern))
                TryDeleteFile(file, ref items, ref bytes);
        }
        catch { }
    }

    private static void TryDeleteFile(string file, ref int items, ref long bytes)
    {
        try
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return;
            var size = new FileInfo(file).Length;
            File.Delete(file);
            items++;
            bytes += size;
        }
        catch { }
    }
}
