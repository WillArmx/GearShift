using System;
using System.Linq;
using System.Management;
using System.Security.Principal;
using Microsoft.Win32;
using GearShift.Models;

namespace GearShift.Services;

public sealed class SystemInfoService
{
    public SystemSnapshot GetSnapshot()
    {
        var build = Environment.OSVersion.Version.Build;
        var is11 = build >= 22000;
        var is10 = build >= 10240 && build < 22000;

        string product = "Windows";
        string display = "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            product = key?.GetValue("ProductName")?.ToString() ?? product;
            display = key?.GetValue("DisplayVersion")?.ToString() ?? key?.GetValue("ReleaseId")?.ToString() ?? "";
            // Windows 11 may still report "Windows 10" in ProductName on some builds
            if (is11 && product.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
                product = "Windows 11";
        }
        catch { }

        return new SystemSnapshot
        {
            ProductName = product,
            DisplayVersion = display,
            Build = build.ToString(),
            BuildNumber = build,
            IsWindows11 = is11,
            IsWindows10 = is10,
            IsSupported = is10 || is11,
            Cpu = GetCpu(),
            Ram = GetRam(),
            Gpu = GetGpu(),
            IsAdministrator = IsAdministrator(),
            IsLaptop = DetectLaptop()
        };
    }

    private static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static string GetCpu()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            foreach (var obj in searcher.Get().Cast<ManagementObject>())
                return (obj["Name"]?.ToString() ?? "CPU").Trim();
        }
        catch { }
        return "Desconocido";
    }

    private static string GetRam()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (var obj in searcher.Get().Cast<ManagementObject>())
            {
                if (obj["TotalPhysicalMemory"] is ulong bytes)
                    return $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
            }
        }
        catch { }
        return "Desconocido";
    }

    private static bool DetectLaptop()
    {
        // Tipo de chasis: portátiles, notebooks, subnotebooks, handheld, etc.
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT ChassisTypes FROM Win32_SystemEnclosure");
            foreach (var obj in searcher.Get().Cast<ManagementObject>())
            {
                if (obj["ChassisTypes"] is Array types)
                {
                    foreach (var v in types)
                    {
                        var code = Convert.ToInt32(v);
                        if (code is 8 or 9 or 10 or 11 or 12 or 14 or 18 or 21 or 30 or 31 or 32)
                            return true;
                    }
                }
            }
        }
        catch { }

        // Presencia de batería como respaldo.
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Battery");
            using var results = searcher.Get();
            foreach (var _ in results.Cast<ManagementObject>())
                return true;
        }
        catch { }

        return false;
    }

    private static string GetGpu()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (var obj in searcher.Get().Cast<ManagementObject>())
                return obj["Name"]?.ToString() ?? "GPU";
        }
        catch { }
        return "Desconocido";
    }
}
