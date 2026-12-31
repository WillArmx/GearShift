using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    private readonly Func<string, RegistryHive, string, string, bool>? _owns;
    private int _batchDepth;
    private bool _pendingSave;
    private bool _loadFailed;

    public BackupService()
        : this(AppDataPaths.SharedDirectory, Tweaks.TweakCatalog.OwnsRegistryValue)
    {
    }

    /// <param name="owns">Indica si un ajuste es dueño de un valor del Registro. state.json se lee
    /// desde una carpeta compartida: una entrada ajena nunca se restaura.</param>
    public BackupService(string baseDirectory, Func<string, RegistryHive, string, string, bool>? owns = null)
    {
        _owns = owns;
        _dir = Path.Combine(baseDirectory, "backups");
        _statePath = Path.Combine(baseDirectory, "state.json");
        Directory.CreateDirectory(_dir);
        Load();
    }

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
            // Un valor fuera de la tabla no se podría restaurar después: sin respaldo no hay cambio.
            if (_owns is not null && !_owns(tweakId, hive, subKey, name)) return false;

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
            var entries = _registry.Where(x => x.Value.TweakId == tweakId && IsOwned(x.Value)).ToList();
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

            // Misma lectura del plan activo que PowerSettingsService: una sola implementación
            // soporta cualquier idioma de Windows.
            var scheme = PowerSettingsService.GetActiveSchemeGuid();
            if (scheme is null) return false;

            _powerPlans[tweakId] = scheme;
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
                string.Equals(entry.TweakId, tweakId, StringComparison.OrdinalIgnoreCase) && IsOwned(entry));
            if (requiredRegistryEntries > 0)
                return registryEntries >= requiredRegistryEntries;

            return registryEntries > 0 || _powerPlans.ContainsKey(tweakId);
        }
    }

    private bool IsOwned(RegistryBackup entry) => _owns is null
        || (Enum.TryParse<RegistryHive>(entry.Hive, out var hive)
            && _owns(entry.TweakId, hive, entry.SubKey, entry.Name));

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
        _loadFailed = false;
        foreach (var candidate in new[] { _statePath, _statePath + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                LoadState(candidate);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ilegible ahora mismo (bloqueado o sin permisos): guardar borraría los respaldos.
                _loadFailed = true;
                return;
            }
            catch
            {
                // Dañado (vacío o a medias): se aparta y se intenta con la copia anterior.
                try { File.Move(candidate, candidate + ".bad", true); }
                catch { _loadFailed = true; return; }
            }
        }
    }

    /// <summary>Vuelve a leer state.json; se usa tras importar respaldos desde otra carpeta.</summary>
    public void Reload()
    {
        lock (_lock)
        {
            _registry.Clear();
            _tweakState.Clear();
            _powerPlans.Clear();
            Load();
        }
    }

    private void LoadState(string path)
    {
        var data = JsonSerializer.Deserialize<StateData>(File.ReadAllText(path))
            ?? throw new JsonException("state.json vacío.");

        foreach (var backup in data.Registry)
        {
            if (!Enum.TryParse<RegistryHive>(backup.Hive, out var hive)) continue;
            _registry[Key(backup.TweakId, hive, backup.View, backup.SubKey, backup.Name)] = backup;
        }
        foreach (var tweak in data.Tweaks) _tweakState[tweak.Key] = tweak.Value;
        foreach (var plan in data.PowerPlans) _powerPlans[plan.Key] = plan.Value;
    }

    private bool Save()
    {
        // Sin haber leído los respaldos existentes no se escribe: primero se reintenta la lectura.
        if (_loadFailed)
        {
            Load();
            if (_loadFailed) return false;
        }
        try
        {
            var data = new StateData
            {
                Registry = new List<RegistryBackup>(_registry.Values),
                Tweaks = new Dictionary<string, bool>(_tweakState),
                PowerPlans = new Dictionary<string, string>(_powerPlans)
            };
            // Volcado a disco antes de reemplazar: un apagón no puede dejar el archivo a medias.
            return DurableIo.WriteAllTextAtomic(_statePath,
                JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }),
                out _, _statePath + ".bak");
        }
        catch { return false; }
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
