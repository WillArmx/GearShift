using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GearShift.Services;

public sealed class BackupService
{
    private readonly string _dir;
    private readonly string _statePath;
    private readonly Dictionary<string, RegistryBackup> _registry = new();
    private readonly Dictionary<string, bool> _tweakState = new();
    private readonly Dictionary<string, string> _powerPlans = new();
    private readonly object _lock = new();
    private int _batchDepth;
    private bool _pendingSave;

    public BackupService()
        : this(AppDataPaths.SharedDirectory)
    {
    }

    public BackupService(string baseDirectory)
    {
        _dir = Path.Combine(baseDirectory, "backups");
        _statePath = Path.Combine(baseDirectory, "state.json");
        _useLegacyState = string.Equals(baseDirectory, AppDataPaths.SharedDirectory, StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(_dir);
        Load();
    }

    /// <summary>True si el estado puede seguirse leyendo de la carpeta anterior.</summary>
    private readonly bool _useLegacyState;

    /// <summary>
    /// Marca que deja constancia de que el estado de la carpeta anterior ya se incorporó
    /// al estado vigente.
    /// </summary>
    private const string StateMergeMarkerName = ".state-merge.v1";

    public void BeginBatch()
    {
        lock (_lock) _batchDepth++;
    }

    public bool EndBatch()
    {
        lock (_lock)
        {
            if (_batchDepth > 0) _batchDepth--;
            if (_batchDepth != 0 || !_pendingSave) return true;
            if (!Save()) return false;
            _pendingSave = false;
            return true;
        }
    }

    public bool BackupRegistryValue(string tweakId, RegistryHive hive, string view, string subKey, string name)
    {
        var keyId = Key(tweakId, hive, view, subKey, name);
        lock (_lock)
        {
            if (_registry.ContainsKey(keyId)) return true;

            var existingKeys = RegistryHelper.GetExistingKeyPaths(hive, view, subKey);
            var keyExisted = RegistryHelper.KeyExists(hive, view, subKey);
            var exists = RegistryHelper.Exists(hive, view, subKey, name);
            var value = exists ? RegistryHelper.GetValue(hive, view, subKey, name) : null;
            RegistryValueKind? kind = null;

            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryHelper.GetView(view));
                using var registryKey = baseKey.OpenSubKey(subKey, false);
                if (exists && registryKey is not null) kind = registryKey.GetValueKind(name);
            }
            catch { }

            _registry[keyId] = new RegistryBackup
            {
                TweakId = tweakId,
                Hive = hive.ToString(),
                View = view,
                SubKey = subKey,
                Name = name,
                KeyExisted = keyExisted,
                ExistingKeys = existingKeys,
                HasKeySnapshot = true,
                Existed = exists,
                Value = SerializeValue(value, kind),
                Kind = kind?.ToString()
            };
            if (RequestSave()) return true;
            _registry.Remove(keyId);
            return false;
        }
    }

    public bool RestoreRegistryForTweak(string tweakId)
    {
        lock (_lock)
        {
            var entries = _registry.Where(x => x.Value.TweakId == tweakId).ToList();
            if (entries.Count == 0) return false;

            foreach (var entry in entries)
            {
                var backup = entry.Value;
                if (!Enum.TryParse<RegistryHive>(backup.Hive, out var hive)) return false;

                bool restored;
                if (!backup.Existed)
                {
                    restored = RegistryHelper.DeleteValue(hive, backup.View, backup.SubKey, backup.Name);
                    if (restored)
                    {
                        if (backup.HasKeySnapshot)
                        {
                            var parts = backup.SubKey.Split('\\', StringSplitOptions.RemoveEmptyEntries);
                            for (var length = parts.Length; length > 0; length--)
                            {
                                var path = string.Join("\\", parts.Take(length));
                                if (backup.ExistingKeys.Contains(path, StringComparer.OrdinalIgnoreCase)) break;
                                if (!RegistryHelper.DeleteKeyIfEmpty(hive, backup.View, path)) break;
                            }
                        }
                    }
                }
                else if (backup.Value is not null && Enum.TryParse<RegistryValueKind>(backup.Kind, out var kind))
                {
                    var value = DeserializeValue(backup.Value, kind);
                    restored = value is not null && RegistryHelper.SetValue(hive, backup.View, backup.SubKey, backup.Name, value, kind);
                }
                else
                {
                    restored = false;
                }

                if (!restored) return false;
            }

            foreach (var entry in entries) _registry.Remove(entry.Key);
            if (RequestSave()) return true;
            foreach (var entry in entries) _registry[entry.Key] = entry.Value;
            return false;
        }
    }

    public bool BackupActivePowerPlan(string tweakId)
    {
        lock (_lock)
        {
            if (_tweakState.TryGetValue(tweakId, out var applied) && !applied)
                _powerPlans.Remove(tweakId);
            if (_powerPlans.ContainsKey(tweakId)) return true;

            var result = ShellRunner.Run("powercfg", "/getactivescheme");
            if (!result.ok) return false;

            var match = Regex.Match(result.stdout, @"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}");
            if (!match.Success) return false;

            _powerPlans[tweakId] = match.Value;
            if (RequestSave()) return true;
            _powerPlans.Remove(tweakId);
            return false;
        }
    }

    public bool RestorePowerPlan(string tweakId)
    {
        lock (_lock)
        {
            if (!_powerPlans.TryGetValue(tweakId, out var scheme)) return false;
            var result = ShellRunner.Run("powercfg", "/setactive " + scheme);
            if (!result.ok) return false;
            _powerPlans.Remove(tweakId);
            if (RequestSave()) return true;
            _powerPlans[tweakId] = scheme;
            return false;
        }
    }

    public void SetTweakState(string tweakId, bool applied)
    {
        lock (_lock)
        {
            if (_tweakState.TryGetValue(tweakId, out var current) && current == applied)
                return;

            _tweakState[tweakId] = applied;
            RequestSave();
        }
    }

    public bool GetTweakState(string tweakId)
    {
        lock (_lock) return _tweakState.TryGetValue(tweakId, out var value) && value;
    }

    /// <summary>Elimina el estado guardado de un tweak que ya no forma parte del catálogo.</summary>
    public bool ForgetTweakState(string tweakId)
    {
        lock (_lock)
        {
            if (!_tweakState.Remove(tweakId)) return true;
            return RequestSave();
        }
    }

    public bool HasRestoreData(string tweakId, int requiredRegistryEntries = 0)
    {
        lock (_lock)
        {
            var registryEntries = _registry.Values.Count(entry =>
                string.Equals(entry.TweakId, tweakId, StringComparison.OrdinalIgnoreCase));
            if (requiredRegistryEntries > 0)
                return registryEntries >= requiredRegistryEntries;

            return registryEntries > 0 || _powerPlans.ContainsKey(tweakId);
        }
    }

    private static string Key(string tweakId, RegistryHive hive, string view, string subKey, string name)
        => $"{tweakId}|{hive}|{view}|{subKey}|{name}";

    private static string? SerializeValue(object? value, RegistryValueKind? kind)
    {
        if (value is null || kind is null) return null;
        return kind switch
        {
            RegistryValueKind.Binary or RegistryValueKind.None when value is byte[] bytes => Convert.ToBase64String(bytes),
            RegistryValueKind.MultiString when value is string[] strings => JsonSerializer.Serialize(strings),
            _ => value.ToString()
        };
    }

    private static object? DeserializeValue(string value, RegistryValueKind kind)
    {
        try
        {
            return kind switch
            {
                RegistryValueKind.DWord when int.TryParse(value, out var number) => number,
                RegistryValueKind.QWord when long.TryParse(value, out var number) => number,
                RegistryValueKind.Binary or RegistryValueKind.None => Convert.FromBase64String(value),
                RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(value) ?? Array.Empty<string>(),
                RegistryValueKind.String or RegistryValueKind.ExpandString => value,
                _ => value
            };
        }
        catch { return null; }
    }

    /// <summary>Estado guardado en la carpeta compartida anterior, si sigue ahí.</summary>
    private string? LegacyStatePath()
    {
        if (!_useLegacyState) return null;
        try
        {
            var legacy = Path.Combine(AppDataPaths.LegacySharedDirectory, "state.json");
            return File.Exists(legacy) ? legacy : null;
        }
        catch { return null; }
    }

    private bool RequestSave()
    {
        if (_batchDepth > 0)
        {
            _pendingSave = true;
            return true;
        }
        return Save();
    }

    private void Load()
    {
        LoadState(_statePath, overwrite: true);

        // La copia heredada nunca pisa un archivo que ya existe en la carpeta vigente, así
        // que los datos de reversión que solo están en la carpeta anterior (los tweaks y el
        // debloat que aplicó la versión previa) se incorporan aquí una sola vez. Sin esto,
        // la vista de restauración aparecería sin cambios que revertir.
        //
        // La marca evita que se vuelvan a incorporar después: si el usuario revierte uno de
        // ellos, no debe reaparecer en el siguiente arranque.
        var legacy = LegacyStatePath();
        if (legacy is null) return;
        if (string.Equals(legacy, _statePath, StringComparison.OrdinalIgnoreCase)) return;

        var marker = Path.Combine(Path.GetDirectoryName(_statePath) ?? _dir, StateMergeMarkerName);
        try { if (File.Exists(marker)) return; } catch { return; }

        var before = _registry.Count + _tweakState.Count + _powerPlans.Count;
        LoadState(legacy, overwrite: false);
        var after = _registry.Count + _tweakState.Count + _powerPlans.Count;
        if (after == before)
        {
            // No había nada que incorporar: la marca basta.
            WriteStateMergeMarker(marker);
            return;
        }

        // Si el estado no se puede guardar (por ejemplo, sin permisos), no se deja la
        // marca: la incorporación se reintentará en el próximo arranque.
        if (!Save()) return;
        WriteStateMergeMarker(marker);
    }

    /// <summary>
    /// Carga un archivo de estado. Con overwrite=false solo se añade lo que falte, de forma
    /// que el estado vigente tiene prioridad y la carpeta anterior rellena huecos.
    /// </summary>
    private void LoadState(string path, bool overwrite)
    {
        try
        {
            if (!File.Exists(path)) return;
            var data = JsonSerializer.Deserialize<StateData>(File.ReadAllText(path));
            if (data is null) return;

            foreach (var backup in data.Registry)
            {
                if (!Enum.TryParse<RegistryHive>(backup.Hive, out var hive)) continue;
                var key = Key(backup.TweakId, hive, backup.View, backup.SubKey, backup.Name);
                if (!overwrite && _registry.ContainsKey(key)) continue;
                _registry[key] = backup;
            }

            foreach (var tweak in data.Tweaks)
            {
                if (!overwrite && _tweakState.ContainsKey(tweak.Key)) continue;
                _tweakState[tweak.Key] = tweak.Value;
            }

            foreach (var plan in data.PowerPlans)
            {
                if (!overwrite && _powerPlans.ContainsKey(plan.Key)) continue;
                _powerPlans[plan.Key] = plan.Value;
            }
        }
        catch { }
    }

    /// <summary>Deja constancia de que el estado heredado ya se incorporó.</summary>
    private static void WriteStateMergeMarker(string marker)
    {
        try { File.WriteAllText(marker, DateTime.UtcNow.ToString("O")); } catch { }
    }

    private bool Save()
    {
        var tempPath = _statePath + ".tmp";
        try
        {
            var data = new StateData
            {
                Registry = new List<RegistryBackup>(_registry.Values),
                Tweaks = new Dictionary<string, bool>(_tweakState),
                PowerPlans = new Dictionary<string, string>(_powerPlans)
            };
            File.WriteAllText(tempPath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tempPath, _statePath, true);
            return true;
        }
        catch
        {
            try { File.Delete(tempPath); } catch { }
            return false;
        }
    }

    public sealed class StateData
    {
        public List<RegistryBackup> Registry { get; set; } = new();
        public Dictionary<string, bool> Tweaks { get; set; } = new();
        public Dictionary<string, string> PowerPlans { get; set; } = new();
    }

    public sealed class RegistryBackup
    {
        public string TweakId { get; set; } = "";
        public string Hive { get; set; } = "";
        public string View { get; set; } = "64";
        public string SubKey { get; set; } = "";
        public string Name { get; set; } = "";
        public bool KeyExisted { get; set; }
        public string[] ExistingKeys { get; set; } = Array.Empty<string>();
        public bool HasKeySnapshot { get; set; }
        public bool Existed { get; set; }
        public string? Value { get; set; }
        public string? Kind { get; set; }
    }
}
