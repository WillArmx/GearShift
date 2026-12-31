using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using GearShift.Models;
using GearShift.Services;
using L = GearShift.Services.LocalizationService;

namespace GearShift.ViewModels;

public sealed partial class MainViewModel
{
    private readonly GameSessionService _gameSessionService = new();
    private readonly GameMemoryGuard _gameMemoryGuard = new();
    private string _gameEngineStatusText = "Motor de juego desactivado.";
    private string _newGameProfileName = "";
    private GameProfileItem? _selectedGameProfile;

    public ObservableCollection<GameProfileItem> GameProfiles { get; } = new();

    public sealed class GameProfileItem : INotifyPropertyChanged
    {
        private readonly GameProfile _model;
        private readonly Action _save;
        private readonly EventHandler _languageHandler;

        public GameProfileItem(GameProfile model, Action save)
        {
            _model = model;
            _save = save;
            _languageHandler = (_, _) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailText)));
            L.LanguageChanged += _languageHandler;
        }

        public void Detach() => L.LanguageChanged -= _languageHandler;

        public GameProfile Model => _model;
        public string Executable => _model.Executable;
        public string Title => string.IsNullOrWhiteSpace(_model.DisplayName) ? _model.Executable : _model.DisplayName;
        public string Subtitle => $"{_model.Executable}.exe";
        public string DetailText
        {
            get
            {
                if (!_model.Enabled) return L.Tr("Perfil desactivado");
                if (_model.UseAuto) return L.Tr("Usa los ajustes automáticos");
                var parts = new List<string>();
                if (_model.CpuAffinityEnabled)
                    parts.Add(L.Tr("CPU: {0}", CpuPresetLabel(_model.CpuAffinityPreset)));
                if (_model.TimerEnabled)
                    parts.Add(L.Tr("Temporizador {0:0.#} ms", _model.TimerResolutionMs));
                if (_model.PowerPlanEnabled)
                    parts.Add(L.Tr("Energía: {0}", PowerPlanLabel(_model.PowerPlanMode)));
                if (_model.NvDrsEnabled)
                    parts.Add(_model.NvFrameLimitFps > 0
                        ? L.Tr("NVIDIA DRS · límite {0} FPS", _model.NvFrameLimitFps)
                        : L.Tr("NVIDIA DRS"));
                return parts.Count == 0 ? L.Tr("Sin ajustes activos") : string.Join(" · ", parts);
            }
        }

        public bool Enabled
        {
            get => _model.Enabled;
            set { if (_model.Enabled == value) return; _model.Enabled = value; Changed(); }
        }

        public bool UseCustom
        {
            get => !_model.UseAuto;
            set
            {
                if (_model.UseAuto == !value) return;
                _model.UseAuto = !value;
                Changed();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UseCustom)));
            }
        }

        public bool CpuAffinityEnabled
        {
            get => _model.CpuAffinityEnabled;
            set { if (_model.CpuAffinityEnabled == value) return; _model.CpuAffinityEnabled = value; Changed(); }
        }

        public int CpuPresetIndex
        {
            get => IndexOf(GameProfileValues.CpuPresets, _model.CpuAffinityPreset);
            set
            {
                var normalized = GameProfileValues.CpuPresets[Math.Clamp(value, 0, GameProfileValues.CpuPresets.Length - 1)];
                if (_model.CpuAffinityPreset == normalized) return;
                _model.CpuAffinityPreset = normalized;
                Changed();
            }
        }

        public bool TimerEnabled
        {
            get => _model.TimerEnabled;
            set { if (_model.TimerEnabled == value) return; _model.TimerEnabled = value; Changed(); }
        }

        public int TimerResolutionIndex
        {
            get => NearestIndex(GameProfileValues.TimerResolutionsMs, _model.TimerResolutionMs);
            set
            {
                var normalized = GameProfileValues.TimerResolutionsMs[
                    Math.Clamp(value, 0, GameProfileValues.TimerResolutionsMs.Length - 1)];
                if (Math.Abs(_model.TimerResolutionMs - normalized) < 0.001) return;
                _model.TimerResolutionMs = normalized;
                Changed();
            }
        }

        public bool PowerPlanEnabled
        {
            get => _model.PowerPlanEnabled;
            set { if (_model.PowerPlanEnabled == value) return; _model.PowerPlanEnabled = value; Changed(); }
        }

        public int PowerPlanIndex
        {
            get => IndexOf(GameProfileValues.PowerPlanModes, _model.PowerPlanMode);
            set
            {
                var normalized = GameProfileValues.PowerPlanModes[Math.Clamp(value, 0, GameProfileValues.PowerPlanModes.Length - 1)];
                if (_model.PowerPlanMode == normalized) return;
                _model.PowerPlanMode = normalized;
                Changed();
            }
        }

        public bool NvDrsEnabled
        {
            get => _model.NvDrsEnabled;
            set { if (_model.NvDrsEnabled == value) return; _model.NvDrsEnabled = value; Changed(); }
        }

        public int NvLowLatencyIndex
        {
            get => Math.Clamp(_model.NvLowLatencyMode, 0, 2);
            set
            {
                var normalized = Math.Clamp(value, 0, 2);
                if (_model.NvLowLatencyMode == normalized) return;
                _model.NvLowLatencyMode = normalized;
                Changed();
            }
        }

        public int NvPowerIndex
        {
            get => Math.Clamp(_model.NvPowerMode, 0, 1);
            set
            {
                var normalized = Math.Clamp(value, 0, 1);
                if (_model.NvPowerMode == normalized) return;
                _model.NvPowerMode = normalized;
                Changed();
            }
        }

        public int NvFrameLimitFps
        {
            get => _model.NvFrameLimitFps;
            set
            {
                var normalized = GameProfileValues.NormalizeFpsLimit(value);
                if (_model.NvFrameLimitFps != normalized)
                {
                    _model.NvFrameLimitFps = normalized;
                    Changed();
                }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NvFrameLimitFps)));
            }
        }

        /// <summary>0 = valor del controlador, 1 = 10 GB, 2 = ilimitada.</summary>
        public int ShaderCacheIndex
        {
            get => Math.Clamp(_model.ShaderCachePreset, 0, 2);
            set
            {
                var normalized = Math.Clamp(value, 0, 2);
                if (_model.ShaderCachePreset == normalized) return;
                _model.ShaderCachePreset = normalized;
                Changed();
            }
        }

        private void Changed()
        {
            _save();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailText)));
        }

        private static int IndexOf(string[] values, string? current)
        {
            var index = Array.FindIndex(values, value => string.Equals(value, current, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? 0 : index;
        }

        private static int NearestIndex(double[] values, double current)
        {
            var best = 0;
            var bestDiff = double.MaxValue;
            for (var i = 0; i < values.Length; i++)
            {
                var diff = Math.Abs(values[i] - current);
                if (diff < bestDiff) { bestDiff = diff; best = i; }
            }
            return best;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static string CpuPresetLabel(string preset) => preset switch
    {
        "PCores" => L.Tr("P-Cores"),
        "Ccd0" => L.Tr("CCD0 (X3D)"),
        "NoSmt" => L.Tr("Sin SMT"),
        "All" => L.Tr("Todos"),
        _ => L.Tr("Auto (topología)")
    };

    private static string PowerPlanLabel(string mode) => mode switch
    {
        "High" => L.Tr("Alto rendimiento"),
        "Ultimate" => L.Tr("Máximo rendimiento"),
        "Balanced" => L.Tr("Equilibrado"),
        _ => L.Tr("Auto")
    };

    private void InitializeGameProfiles()
    {
        foreach (var profile in Settings.GameProfiles)
            GameProfiles.Add(new GameProfileItem(profile, OnGameProfileChanged));
        SelectedGameProfile = GameProfiles.FirstOrDefault();
    }

    public GameProfileItem? SelectedGameProfile
    {
        get => _selectedGameProfile;
        set
        {
            if (ReferenceEquals(_selectedGameProfile, value)) return;
            _selectedGameProfile = value;
            OnPropertyChanged();
        }
    }

    public string NewGameProfileName
    {
        get => _newGameProfileName;
        set
        {
            _newGameProfileName = value ?? "";
            OnPropertyChanged();
        }
    }

    public void AddGameProfile(string? rawName = null)
    {
        var source = rawName ?? NewGameProfileName;
        var executable = GameProfileValues.NormalizeExecutable(source);
        if (executable.Length == 0)
        {
            StatusText = L.Tr("Escribe el nombre del ejecutable del juego (por ejemplo Cyberpunk2077.exe).");
            return;
        }
        var existing = GameProfiles.FirstOrDefault(item =>
            string.Equals(item.Executable, executable, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            SelectedGameProfile = existing;
            NewGameProfileName = "";
            StatusText = L.Tr("Ya existe un perfil para {0}.", executable + ".exe");
            return;
        }

        var model = new GameProfile
        {
            Executable = executable,
            DisplayName = executable,
            Enabled = true,
            UseAuto = true
        };
        Settings.GameProfiles.Add(model);
        var item = new GameProfileItem(model, OnGameProfileChanged);
        GameProfiles.Add(item);
        SelectedGameProfile = item;
        NewGameProfileName = "";
        _settingsService.ScheduleSave();
        StatusText = L.Tr("Perfil de juego añadido: {0}.", executable + ".exe");
        AppendLog(L.Tr("[JUEGO] Perfil añadido: {0}.", executable + ".exe"), LogLevel.Info);
    }

    public void RemoveGameProfile(GameProfileItem? item)
    {
        if (item is null) return;
        GameProfiles.Remove(item);
        item.Detach();
        Settings.GameProfiles.Remove(item.Model);
        if (ReferenceEquals(SelectedGameProfile, item))
            SelectedGameProfile = GameProfiles.FirstOrDefault();
        _settingsService.ScheduleSave();
        StatusText = L.Tr("Perfil de juego quitado: {0}.", item.Executable + ".exe");
        AppendLog(L.Tr("[JUEGO] Perfil quitado: {0}.", item.Executable + ".exe"), LogLevel.Info);
    }

    private void OnGameProfileChanged()
    {
        _settingsService.ScheduleSave();
    }

    public bool GameEngineEnabled
    {
        get => Settings.GameEngineEnabled;
        set
        {
            if (Settings.GameEngineEnabled == value) return;
            Settings.GameEngineEnabled = value;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            SyncResidentServicesLoop();
            // El bucle puede seguir por otra función: aquí se devuelven afinidad, plan y perfiles.
            if (!value && !EngineRunning) try { _gameSessionService.EndAll(); } catch { }
            RefreshGameEngineStatus();
        }
    }

    public bool GameEngineAutoDetect
    {
        get => Settings.GameEngineAutoDetect;
        set { if (Settings.GameEngineAutoDetect == value) return; Settings.GameEngineAutoDetect = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }

    public bool GameEngineCpuAffinity
    {
        get => Settings.GameEngineCpuAffinity;
        set { if (Settings.GameEngineCpuAffinity == value) return; Settings.GameEngineCpuAffinity = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }

    public int GameEngineCpuPresetIndex
    {
        get => Math.Max(0, Array.FindIndex(GameProfileValues.CpuPresets,
            item => string.Equals(item, GameProfileValues.NormalizeCpuPreset(Settings.GameEngineCpuPreset), StringComparison.OrdinalIgnoreCase)));
        set
        {
            var normalized = GameProfileValues.CpuPresets[Math.Clamp(value, 0, GameProfileValues.CpuPresets.Length - 1)];
            if (Settings.GameEngineCpuPreset == normalized) return;
            Settings.GameEngineCpuPreset = normalized;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    public bool GameEngineTimer
    {
        get => Settings.GameEngineTimer;
        set { if (Settings.GameEngineTimer == value) return; Settings.GameEngineTimer = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }

    public int GameEngineTimerIndex
    {
        get
        {
            var normalized = GameProfileValues.NormalizeTimerMs(Settings.GameEngineTimerMs);
            var index = Array.FindIndex(GameProfileValues.TimerResolutionsMs, value => Math.Abs(value - normalized) < 0.001);
            return index < 0 ? 1 : index;
        }
        set
        {
            var normalized = GameProfileValues.TimerResolutionsMs[
                Math.Clamp(value, 0, GameProfileValues.TimerResolutionsMs.Length - 1)];
            if (Math.Abs(Settings.GameEngineTimerMs - normalized) < 0.001) return;
            Settings.GameEngineTimerMs = normalized;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    public bool GameEnginePowerPlan
    {
        get => Settings.GameEnginePowerPlan;
        set { if (Settings.GameEnginePowerPlan == value) return; Settings.GameEnginePowerPlan = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }

    public int GameEnginePowerPlanIndex
    {
        get => Math.Max(0, Array.FindIndex(GameProfileValues.PowerPlanModes,
            item => string.Equals(item, GameProfileValues.NormalizePowerPlanMode(Settings.GameEnginePowerPlanMode), StringComparison.OrdinalIgnoreCase)));
        set
        {
            var normalized = GameProfileValues.PowerPlanModes[Math.Clamp(value, 0, GameProfileValues.PowerPlanModes.Length - 1)];
            if (Settings.GameEnginePowerPlanMode == normalized) return;
            Settings.GameEnginePowerPlanMode = normalized;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    public bool GameEngineNvDrs
    {
        get => Settings.GameEngineNvDrs;
        set { if (Settings.GameEngineNvDrs == value) return; Settings.GameEngineNvDrs = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }

    /// <summary>Caché de shaders NVIDIA para todos los juegos: 0 = controlador, 1 = 10 GB, 2 = ilimitada.</summary>
    public int GameEngineShaderCacheIndex
    {
        get => Math.Clamp(Settings.GameEngineShaderCache, 0, 2);
        set
        {
            var normalized = Math.Clamp(value, 0, 2);
            if (Settings.GameEngineShaderCache == normalized) return;
            Settings.GameEngineShaderCache = normalized;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
        }
    }

    public bool GameEngineOnlyOnAc
    {
        get => Settings.GameEngineOnlyOnAc;
        set { if (Settings.GameEngineOnlyOnAc == value) return; Settings.GameEngineOnlyOnAc = value; _settingsService.ScheduleSave(); OnPropertyChanged(); }
    }

    public bool GameEngineAutoAlignInterrupts
    {
        get => Settings.GameEngineAutoAlignInterrupts;
        set
        {
            if (Settings.GameEngineAutoAlignInterrupts == value) return;
            Settings.GameEngineAutoAlignInterrupts = value;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            _ = ApplyGameInterruptAlignmentAsync(value);
        }
    }

    private async Task ApplyGameInterruptAlignmentAsync(bool enable)
    {
        StatusText = enable
            ? "Alineando interrupciones y RSS según la topología CPU..."
            : "Restaurando interrupciones y RSS guardados...";
        var topo = CpuTopology;
        if (enable)
        {
            var (irqMessage, rssMessage) = await Task.Run(() =>
            {
                _latencyService.AutoOptimizeInterrupts(topo, _backup, out var irq);
                _latencyService.AutoAlignAllNicRss(topo, out var rss);
                return (irq, rss);
            });
            StatusText = $"{irqMessage} {rssMessage}".Trim();
            AppendLog(L.Tr("[JUEGO] Interrupciones: {0}", StatusText), LogLevel.Info);
        }
        else
        {
            var (message, hasErrors) = await Task.Run(() =>
            {
                var res = _latencyService.RestoreAllStored(msg => AppendLog(L.Tr("[JUEGO] {0}", msg)));
                return (L.Tr("Interrupciones y RSS restaurados: {0}; con error: {1}.", res.Restored, res.Failed), res.Failed > 0);
            });
            StatusText = message;
            AppendLog(L.Tr("[JUEGO] {0}", message), hasErrors ? LogLevel.Warning : LogLevel.Info);
        }
    }

    public string GameEngineStatusText
    {
        get => L.Tr(_gameEngineStatusText);
        private set
        {
            if (_gameEngineStatusText == value) return;
            _gameEngineStatusText = value;
            OnPropertyChanged();
        }
    }

    public void RefreshGameEngineStatus()
    {
        try
        {
            var fromEngine = ReadSharedStatusFile(GameSessionService.StatusPath);
            if (!string.IsNullOrWhiteSpace(fromEngine))
            {
                GameEngineStatusText = fromEngine;
                return;
            }
            if (!Settings.GameEngineEnabled)
                GameEngineStatusText = "Motor de juego desactivado.";
            else
                GameEngineStatusText = "Motor de juego activo: esperando un juego.";
        }
        catch
        {
            GameEngineStatusText = "Estado del motor de juego desconocido.";
        }
    }

    // ---------- Guarda de memoria por sesión de juego ----------

    public bool GameMemoryGuardEnabled
    {
        get => Settings.GameMemoryGuardEnabled;
        set
        {
            if (Settings.GameMemoryGuardEnabled == value) return;
            Settings.GameMemoryGuardEnabled = value;
            _settingsService.ScheduleSave();
            OnPropertyChanged();
            SyncResidentServicesLoop();
            RefreshGameGuardStatus();
        }
    }

    public string GameGuardStatusText
    {
        get
        {
            var count = _gameMemoryGuard.SuspendedCount;
            if (count <= 0)
                return Settings.GameMemoryGuardEnabled
                    ? L.Tr("Guarda de memoria: esperando un juego.")
                    : L.Tr("Guarda de memoria: desactivada.");

            var names = _gameMemoryGuard.SuspendedNames;
            var sample = names.Count > 0
                ? " (" + string.Join(", ", names.Take(4)) + (names.Count > 4 ? "…" : "") + ")"
                : "";
            return L.Tr("Guarda de memoria: {0} apps de fondo suspendidas durante el juego{1}.",
                count, sample);
        }
    }

    public void RefreshGameGuardStatus() => OnPropertyChanged(nameof(GameGuardStatusText));

    /// <summary>Reanuda manualmente las apps suspendidas por la guarda (botón del panel).</summary>
    public void RestoreGameGuard()
    {
        var resumed = _gameMemoryGuard.RestoreAll();
        RefreshGameGuardStatus();
        StatusText = resumed > 0
            ? L.Tr("Se reanudaron {0} apps de fondo.", resumed)
            : L.Tr("No hay apps suspendidas que reanudar.");
        AppendLog(L.Tr("[JUEGO] Guarda de memoria: {0} apps reanudadas.", resumed), LogLevel.Info);
    }
}
