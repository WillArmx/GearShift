using System;
using System.Collections.Generic;
using GearShift.Models;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed class TweakService
{
    private readonly BackupService _backup;
    private readonly SystemInfoService _systemInfo;

    public TweakService(BackupService backup, SystemInfoService systemInfo)
    {
        _backup = backup;
        _systemInfo = systemInfo;
    }

    /// <summary>Carga datos en caché sin presentarlos como estado confirmado antes del escaneo.</summary>
    public void LoadSavedStates(IEnumerable<Tweak> tweaks)
    {
        foreach (var t in tweaks)
        {
            t.IsApplied = _backup.GetTweakState(t.Id);
            t.HasRestoreData = HasRestoreData(t);
            t.IsStateVerified = false;
            t.StatusNote = "Pendiente de escaneo";
        }
    }

    public void RefreshAppliedStates(IEnumerable<Tweak> tweaks)
    {
        // Un único inventario AppX compartido por todos los tweaks de este ciclo de detección.
        var ctx = new TweakExecutionContext { Backup = _backup, SystemInfo = _systemInfo, Appx = new AppxInventory() };

        // Agrupa las escrituras de state.json: una sola persistencia al final del ciclo.
        _backup.BeginBatch();
        try
        {
            foreach (var t in tweaks)
            {
                bool? detected = null;
                try
                {
                    if (t.Detect is not null)
                        detected = t.Detect(ctx);
                }
                catch
                {
                    detected = null;
                }

                var hasRestoreData = HasRestoreData(t);
                var verified = detected.HasValue;
                var applied = detected.GetValueOrDefault(false);
                string note;

                if (detected.HasValue)
                {
                    note = applied
                        ? (t.Reversible
                            ? hasRestoreData ? "Detectado · restauración disponible" : "Detectado · sin respaldo"
                            : "Detectado · no reversible")
                        : "Estado detectado";
                    // Solo persistimos resultados confirmados; un error de lectura no pisa el estado guardado.
                    _backup.SetTweakState(t.Id, applied);
                }
                else
                {
                    // No se muestra el último estado guardado como si fuera una lectura actual.
                    note = "No se pudo verificar";
                }

                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                Action update = () =>
                {
                    // Revoca primero una verificación anterior si la nueva lectura no fue concluyente.
                    if (!verified) t.IsStateVerified = false;
                    t.IsApplied = applied;
                    t.HasRestoreData = hasRestoreData;
                    t.IsStateVerified = verified;
                    t.StatusNote = note;
                };
                if (dispatcher is null || dispatcher.CheckAccess()) update();
                // BeginInvoke: Invoke desde un hilo de trabajo esperaría a la UI y colgaría la app.
                else
                {
                    try { dispatcher.BeginInvoke(update); } catch { }
                }
            }
        }
        finally
        {
            _backup.EndBatch();
        }
    }

    /// <summary>Relee los respaldos compartidos tras importarlos desde otra carpeta.</summary>
    public void ReloadBackups() => _backup.Reload();

    /// <summary>El cambio se ve en la interfaz: se aplica siempre en el hilo de UI.</summary>
    private static void SetAppliedOnUi(Tweak tweak, bool applied)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        Action update = () => tweak.IsApplied = applied;
        if (dispatcher is null || dispatcher.CheckAccess()) update();
        else
        {
            try { dispatcher.BeginInvoke(update); } catch { }
        }
    }

    private bool HasRestoreData(Tweak tweak)
    {
        try
        {
            return tweak.HasCustomRestoreData?.Invoke()
                ?? _backup.HasRestoreData(tweak.Id, tweak.RequiredRestoreEntries);
        }
        catch
        {
            return false;
        }
    }

    public TweakResult Apply(Tweak tweak, Action<string>? log = null)
    {
        if (tweak.Apply is null) return new(false, L.Tr("Sin acción de aplicar."));
        var ctx = new TweakExecutionContext { Backup = _backup, SystemInfo = _systemInfo, Log = log };
        try
        {
            var res = tweak.Apply(ctx);
            if (res.Success)
            {
                SetAppliedOnUi(tweak, true);
                _backup.SetTweakState(tweak.Id, true);
            }
            return new TweakResult(res.Success, L.Tr(res.Message));
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    public TweakResult Revert(Tweak tweak, Action<string>? log = null)
    {
        if (!tweak.Reversible) return new(false, L.Tr("Este ajuste no es reversible automáticamente."));
        var ctx = new TweakExecutionContext { Backup = _backup, SystemInfo = _systemInfo, Log = log };
        try
        {
            TweakResult res;
            if (tweak.Revert is not null)
                res = tweak.Revert(ctx);
            else
            {
                var restored = _backup.RestoreRegistryForTweak(tweak.Id);
                res = new(restored, restored
                    ? L.Tr("Valores de registro restaurados desde respaldo.")
                    : L.Tr("No se encontró un respaldo válido para este ajuste."));
            }
            if (res.Success)
            {
                SetAppliedOnUi(tweak, false);
                _backup.SetTweakState(tweak.Id, false);
            }
            return new TweakResult(res.Success, L.Tr(res.Message));
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }

    /// <summary>
    /// Restaura ajustes retirados en versiones anteriores cuando GearShift conserva un respaldo
    /// creado por el propio tweak; nunca cambia una preferencia ajena a la aplicación.
    /// </summary>
    public List<string> RestoreRetiredTweaks()
    {
        var messages = new List<string>();
        RestoreRemovedLocationTweak(out var locationMsg);
        if (!string.IsNullOrWhiteSpace(locationMsg))
            messages.Add(locationMsg);

        string[] retiredIds =
        {
            "perf.large_system_cache_off",
            "net.network_throttling",
            "net.system_responsiveness",
            "net.games_mmcss",
            "net.tcp_ack_nodelay",
            "system.ntfs_last_access_off",
            // Acciones que ahora viven fuera del catálogo (Limpiador y botones de restauración).
            "system.cleanup_temp",
            "system.restore_point"
        };

        foreach (var id in retiredIds)
        {
            try
            {
                if (!_backup.HasRestoreData(id, 1))
                {
                    _backup.ForgetTweakState(id);
                    continue;
                }

                if (_backup.RestoreRegistryForTweak(id))
                {
                    _backup.ForgetTweakState(id);
                    messages.Add(L.Tr("Ajuste retirado '{0}' restaurado desde respaldo.", id));
                }
            }
            catch (Exception ex)
            {
                messages.Add(L.Tr("No se pudo restaurar el ajuste retirado '{0}': {1}", id, ex.Message));
            }
        }

        return messages;
    }

    public bool RestoreRemovedLocationTweak(out string message)
    {
        const string id = "privacy.location";
        if (!_backup.HasRestoreData(id, 1))
        {
            _backup.ForgetTweakState(id);
            message = "";
            return true;
        }

        try
        {
            if (!_backup.RestoreRegistryForTweak(id))
            {
                message = L.Tr("No se pudo restaurar el permiso de ubicación aplicado por una versión anterior.");
                return false;
            }

            _backup.ForgetTweakState(id);
            message = L.Tr("Permiso de ubicación restaurado: el tweak retirado ya no afecta al sistema.");
            return true;
        }
        catch (Exception ex)
        {
            message = L.Tr("No se pudo restaurar el permiso de ubicación anterior: {0}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Restaura todos los ajustes que tienen una copia de seguridad completa. Se usa en la
    /// desinstalación sin interfaz: nunca inventa valores predeterminados ni elimina datos
    /// de recuperación cuando una restauración queda incompleta.
    /// </summary>
    public (int Restored, int Failed, int Unavailable) RevertAllAvailable(
        IEnumerable<Tweak> tweaks, Action<string>? log = null)
    {
        var restored = 0;
        var failed = 0;
        var unavailable = 0;

        foreach (var tweak in tweaks.GroupBy(t => t.Id).Select(g => g.First()))
        {
            bool hasAnyBackup;
            try
            {
                hasAnyBackup = tweak.HasCustomRestoreData?.Invoke()
                    ?? _backup.HasRestoreData(tweak.Id);
            }
            catch (Exception ex)
            {
                failed++;
                log?.Invoke(L.Tr("[REVERT] {0}: no se pudo comprobar el respaldo: {1}", tweak.Id, ex.Message));
                continue;
            }

            if (!hasAnyBackup) continue;
            if (!tweak.Reversible)
            {
                unavailable++;
                log?.Invoke(L.Tr("[REVERT] {0}: no tiene restauración automática (p. ej., una aplicación desinstalada).", tweak.Id));
                continue;
            }
            if (!HasRestoreData(tweak))
            {
                failed++;
                log?.Invoke(L.Tr("[REVERT] {0}: el respaldo existe pero está incompleto o no es válido.", tweak.Id));
                continue;
            }

            var result = Revert(tweak, log);
            if (result.Success) restored++;
            else failed++;
            log?.Invoke(L.Tr("[REVERT] {0}: {1}", tweak.Id, result.Message));
        }

        return (restored, failed, unavailable);
    }
}
