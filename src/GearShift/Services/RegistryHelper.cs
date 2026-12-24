using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace GearShift.Services;

public static class RegistryHelper
{
    public static object? GetValue(RegistryHive hive, string view, string subKey, string name)
    {
        TryGetValue(hive, view, subKey, name, out var value);
        return value;
    }

    /// <summary>Devuelve false solo cuando no se pudo consultar el Registro; un valor inexistente es una lectura válida.</summary>
    public static bool TryGetValue(RegistryHive hive, string view, string subKey, string name, out object? value)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, GetView(view));
            using var key = baseKey.OpenSubKey(subKey, false);
            value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return true;
        }
        catch
        {
            value = null;
            return false;
        }
    }

    public static bool KeyExists(RegistryHive hive, string view, string subKey)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, GetView(view));
            using var key = baseKey.OpenSubKey(subKey, false);
            return key is not null;
        }
        catch { return false; }
    }

    public static string[] GetExistingKeyPaths(RegistryHive hive, string view, string subKey)
    {
        var existing = new List<string>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, GetView(view));
            var parts = subKey.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var current = "";

            foreach (var part in parts)
            {
                current = current.Length == 0 ? part : current + "\\" + part;
                using var key = baseKey.OpenSubKey(current, false);
                if (key is not null) existing.Add(current);
            }
        }
        catch { }
        return existing.ToArray();
    }

    public static bool Exists(RegistryHive hive, string view, string subKey, string name)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, GetView(view));
            using var key = baseKey.OpenSubKey(subKey, false);
            return key?.GetValue(name, null) is not null;
        }
        catch { return false; }
    }

    public static bool SetValue(RegistryHive hive, string view, string subKey, string name, object value, RegistryValueKind kind)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, GetView(view));
            using var key = baseKey.CreateSubKey(subKey, true);
            if (key is null) return false;
            key.SetValue(name, value, kind);
            return true;
        }
        catch { return false; }
    }

    public static bool DeleteValue(RegistryHive hive, string view, string subKey, string name)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, GetView(view));
            using var key = baseKey.OpenSubKey(subKey, true);
            if (key is null || key.GetValue(name, null) is null) return true;
            key.DeleteValue(name, false);
            return true;
        }
        catch { return false; }
    }

    public static bool DeleteKeyIfEmpty(RegistryHive hive, string view, string subKey)
    {
        try
        {
            var split = subKey.LastIndexOf('\\');
            if (split < 1 || split == subKey.Length - 1) return false;

            using var baseKey = RegistryKey.OpenBaseKey(hive, GetView(view));
            using var parent = baseKey.OpenSubKey(subKey[..split], true);
            if (parent is null) return true;

            var leaf = subKey[(split + 1)..];
            using var key = parent.OpenSubKey(leaf, false);
            if (key is null) return true;
            if (key.GetValueNames().Length > 0 || key.GetSubKeyNames().Length > 0) return true;

            parent.DeleteSubKey(leaf, false);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Lee un DWord de una clave ya abierta; null si no existe o no es un número.</summary>
    public static int? ReadInt(RegistryKey key, string name)
    {
        try
        {
            var value = key.GetValue(name);
            return value is null ? null : Convert.ToInt32(value);
        }
        catch { return null; }
    }

    /// <summary>Devuelve un DWord a su valor original, o borra la entrada si no existía.</summary>
    public static void RestoreInt(RegistryKey key, string name, int? original)
    {
        if (original.HasValue) key.SetValue(name, original.Value, RegistryValueKind.DWord);
        else key.DeleteValue(name, false);
    }

    public static RegistryView GetView(string view) => view?.ToLowerInvariant() switch
    {
        "32" or "registry32" => RegistryView.Registry32,
        "64" or "registry64" => RegistryView.Registry64,
        _ => Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32
    };
}
