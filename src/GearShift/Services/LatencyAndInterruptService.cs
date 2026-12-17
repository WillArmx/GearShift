using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.Json;
using Microsoft.Win32;
using System.ComponentModel;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed record DpcSample(
    double DpcTimePercent,
    double InterruptTimePercent,
    double DpcsPerSec,
    string HealthSource,
    string HintSource)
{
    public string HealthLabel => LocalizationService.Tr(HealthSource);
    public string TopDriverHint => LocalizationService.Tr(HintSource);
}

public sealed class PciInterruptDevice : INotifyPropertyChanged
{
    public PciInterruptDevice()
    {
        LocalizationService.LanguageChanged += (_, _) =>
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CategoryText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AffinitySummary)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MsiSummary)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RiskLabel)));
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FriendlyName { get; init; } = "";
    public string Category { get; init; } = "";
    public string CategoryText => LocalizationService.Tr(Category);
    public string InstanceId { get; init; } = "";
    public string RegistryPath { get; init; } = "";
    public bool MsiSupported { get; init; }
    public bool MsiKeyExisted { get; init; }
    public int MsiLimit { get; init; }
    public int DevicePolicy { get; init; }
    public bool PolicyExisted { get; init; }
    public long AffinityMask { get; init; }
    public string AffinitySummary => DevicePolicy == 4 && AffinityMask > 0
        ? CpuTopologyService.FormatMask(AffinityMask)
        : LocalizationService.Tr("Automático (Windows)");
    public string MsiSummary => MsiSupported
        ? (MsiLimit > 0 ? LocalizationService.Tr("MSI/MSI-X (límite {0})", MsiLimit) : LocalizationService.Tr("MSI/MSI-X activo"))
        : "Line-Based (IRQ)";
    public string RiskLabel => Category switch
    {
        "Almacenamiento / NVMe" => LocalizationService.Tr("Alto riesgo (requiere MSI en NVMe)"),
        "Audio" or "USB / xHCI" => LocalizationService.Tr("Moderado (probar estabilidad)"),
        _ => LocalizationService.Tr("Moderado (requiere reiniciar)")
    };
}

public sealed class NicRssInfo : INotifyPropertyChanged
{
    public NicRssInfo()
    {
        LocalizationService.LanguageChanged += (_, _) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string AdapterName { get; init; } = "";
    public string InterfaceDescription { get; init; } = "";
    public bool RssEnabled { get; init; }
    public int MaxProcessors { get; init; }
    public int BaseProcessorNumber { get; init; }
    public int MaxProcessorNumber { get; init; }
    public string Summary => RssEnabled
        ? LocalizationService.Tr("RSS activo · {0} colas (CPU {1}–{2})", MaxProcessors, BaseProcessorNumber, MaxProcessorNumber)
        : LocalizationService.Tr("RSS desactivado o no compatible");
}

// Monitor DPC/ISR, gestor de Interrupt Affinity Policy (MSI/MSI-X) y colas RSS de red
// con respaldo y restauración exacta por dispositivo.
public sealed class LatencyAndInterruptService : IDisposable
{
    private sealed class IrqBackupEntry
    {
        public string RegistryPath { get; set; } = "";
        public bool MsiKeyExisted { get; set; }
        public bool MsiSupported { get; set; }
        public bool PolicyExisted { get; set; }
        public int DevicePolicy { get; set; }
        public long AffinityMask { get; set; }
    }

    private sealed class RssBackupEntry
    {
        public bool Enabled { get; set; }
        public int BaseProcessorNumber { get; set; }
        public int MaxProcessorNumber { get; set; }
        public int MaxProcessors { get; set; }
    }

    private readonly object _sampleSync = new();
    private PerformanceCounter? _dpcPercent;
    private PerformanceCounter? _irqPercent;
    private PerformanceCounter? _dpcsPerSec;
    private bool _countersInit;

    private static string IrqBackupFile => Path.Combine(AppDataPaths.SharedDirectory, "irq-backups.json");
    private static string RssBackupFile => Path.Combine(AppDataPaths.SharedDirectory, "rss-backups.json");

    public DpcSample SampleDpc()
    {
        // La telemetría periódica y la actualización manual pueden coincidir; los contadores
        // de rendimiento no son seguros entre hilos y sus lecturas se mezclarían.
        lock (_sampleSync)
        {
            EnsureCounters();
            double dpc = 0, irq = 0, rate = 0;
            try
            {
                if (_dpcPercent is not null) dpc = Math.Round(_dpcPercent.NextValue(), 2);
                if (_irqPercent is not null) irq = Math.Round(_irqPercent.NextValue(), 2);
                if (_dpcsPerSec is not null) rate = Math.Round(_dpcsPerSec.NextValue(), 0);
            }
            catch { }

            var health = (dpc + irq) switch
            {
                <= 1.5 => "Óptima (sin picos DPC/ISR)",
                <= 4.5 => "Moderada (carga normal de drivers)",
                _ => "Elevada (revisa drivers de red, audio o USB)"
            };

            var hint = dpc + irq > 3.5
                ? "Sugerencia: separa GPU, USB xHCI y Red en núcleos distintos en la subpestaña MSI-X."
                : "Carga de interrupciones estable.";

            return new DpcSample(dpc, irq, rate, health, hint);
        }
    }

    private void EnsureCounters()
    {
        if (_countersInit) return;
        _countersInit = true;
        try
        {
            _dpcPercent = new PerformanceCounter("Processor", "% DPC Time", "_Total", true);
            _irqPercent = new PerformanceCounter("Processor", "% Interrupt Time", "_Total", true);
            _dpcsPerSec = new PerformanceCounter("Processor", "DPCs Queued/sec", "_Total", true);
            _dpcPercent.NextValue();
            _irqPercent.NextValue();
            _dpcsPerSec.NextValue();
        }
        catch
        {
            _dpcPercent = null;
            _irqPercent = null;
            _dpcsPerSec = null;
        }
    }

    public List<PciInterruptDevice> EnumeratePciDevices()
    {
        var list = new List<PciInterruptDevice>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID, PNPClass FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'PCI\\\\%'");
            foreach (var obj in searcher.Get().Cast<ManagementObject>())
            {
                var pnpId = obj["PNPDeviceID"]?.ToString() ?? "";
                var name = obj["Name"]?.ToString() ?? pnpId;
                var pnpClass = obj["PNPClass"]?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(pnpId)) continue;

                var cat = pnpClass.ToUpperInvariant() switch
                {
                    "DISPLAY" => "GPU",
                    "NET" => "Red",
                    "USB" => "USB / xHCI",
                    "SCSIADAPTER" or "DISKDRIVE" or "HDC" => "Almacenamiento / NVMe",
                    "MEDIA" => "Audio",
                    _ => ""
                };
                if (string.IsNullOrEmpty(cat)) continue;

                var regPath = $@"SYSTEM\CurrentControlSet\Enum\{pnpId}";
                using var devKey = Registry.LocalMachine.OpenSubKey(regPath);
                if (devKey is null) continue;

                var msiPath = $@"{regPath}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
                var affPath = $@"{regPath}\Device Parameters\Interrupt Management\Affinity Policy";

                bool msi = false;
                bool msiExisted = false;
                int limit = 0;
                using (var msiKey = Registry.LocalMachine.OpenSubKey(msiPath))
                {
                    if (msiKey?.GetValue("MSISupported") is int m)
                    {
                        msi = m == 1;
                        msiExisted = true;
                    }
                    if (msiKey?.GetValue("MessageNumberLimit") is int l) limit = l;
                }

                int policy = 0;
                bool policyExisted = false;
                long mask = 0;
                using (var affKey = Registry.LocalMachine.OpenSubKey(affPath))
                {
                    if (affKey?.GetValue("DevicePolicy") is int p)
                    {
                        policy = p;
                        policyExisted = true;
                    }
                    if (affKey?.GetValue("AssignmentSetOverride") is byte[] bytes && bytes.Length > 0)
                    {
                        for (var i = 0; i < Math.Min(8, bytes.Length); i++)
                            mask |= (long)bytes[i] << (i * 8);
                    }
                }

                list.Add(new PciInterruptDevice
                {
                    FriendlyName = name,
                    Category = cat,
                    InstanceId = pnpId,
                    RegistryPath = regPath,
                    MsiSupported = msi,
                    MsiKeyExisted = msiExisted,
                    MsiLimit = limit,
                    DevicePolicy = policy,
                    PolicyExisted = policyExisted,
                    AffinityMask = mask
                });
            }
        }
        catch { }

        return list.OrderBy(d => d.Category).ThenBy(d => d.FriendlyName).ToList();
    }

    public bool ApplyInterruptPolicy(PciInterruptDevice device, bool enableMsi, long affinityMask, BackupService backup, out string error)
    {
        error = "";
        if (!TryLoadJsonDict<IrqBackupEntry>(IrqBackupFile, out var dict, out var readError))
        {
            error = L.Tr("El respaldo de IRQ no es válido; no se cambió nada: {0}", readError);
            return false;
        }

        // El respaldo va antes de escribir. Si la app se cierra a medias, todavía se puede
        // restaurar lo de antes.
        var hadBackup = dict.ContainsKey(device.InstanceId);
        if (!hadBackup)
        {
            // El respaldo se guarda antes de escribir: si la escritura falla o la app se
            // cierra a medias, la restauración exacta sigue disponible.
            dict[device.InstanceId] = new IrqBackupEntry
            {
                RegistryPath = device.RegistryPath,
                MsiKeyExisted = device.MsiKeyExisted,
                MsiSupported = device.MsiSupported,
                PolicyExisted = device.PolicyExisted,
                DevicePolicy = device.DevicePolicy,
                AffinityMask = device.AffinityMask
            };
            try
            {
                SaveJsonDictAtomic(IrqBackupFile, dict);
            }
            catch (Exception ex)
            {
                dict.Remove(device.InstanceId);
                error = L.Tr("No se pudo guardar el respaldo de IRQ; no se cambió nada: {0}", ex.Message);
                return false;
            }
        }

        try
        {
            var msiPath = $@"{device.RegistryPath}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
            var affPath = $@"{device.RegistryPath}\Device Parameters\Interrupt Management\Affinity Policy";

            using (var msiKey = Registry.LocalMachine.CreateSubKey(msiPath, true)
                ?? throw new IOException(L.Tr("No se pudo abrir la clave MSI del dispositivo.")))
            {
                msiKey.SetValue("MSISupported", enableMsi ? 1 : 0, RegistryValueKind.DWord);
                if (msiKey.GetValue("MSISupported") is not int written || written != (enableMsi ? 1 : 0))
                    throw new IOException(L.Tr("Windows no confirmó MSISupported en el dispositivo."));
            }

            using (var affKey = Registry.LocalMachine.CreateSubKey(affPath, true)
                ?? throw new IOException(L.Tr("No se pudo abrir la clave de afinidad del dispositivo.")))
            {
                if (affinityMask > 0)
                {
                    affKey.SetValue("DevicePolicy", 4, RegistryValueKind.DWord);
                    affKey.SetValue("AssignmentSetOverride", BitConverter.GetBytes(affinityMask), RegistryValueKind.Binary);
                }
                else
                {
                    affKey.DeleteValue("DevicePolicy", false);
                    affKey.DeleteValue("AssignmentSetOverride", false);
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            // Si algo falla, deshacemos con el respaldo que acabamos de guardar. Si la vuelta
            // atrás también falla, dejamos el respaldo para reintentarlo.
            if (ResetInterruptPolicy(device, out var rollbackError))
                error = L.Tr("No se pudo aplicar la política de interrupciones; se recuperó el estado anterior. {0}", ex.Message);
            else
                error = L.Tr("No se pudo aplicar la política y la reversión quedó incompleta. El respaldo se conserva. {0} / {1}", ex.Message, rollbackError);
            return false;
        }
    }

    public bool ResetInterruptPolicy(PciInterruptDevice device, out string error)
    {
        error = "";
        try
        {
            if (!TryLoadJsonDict<IrqBackupEntry>(IrqBackupFile, out var dict, out var readError))
            {
                error = L.Tr("El respaldo de IRQ no es válido: {0}", readError);
                return false;
            }
            if (!dict.TryGetValue(device.InstanceId, out var entry) || entry is null)
            {
                // Sin respaldo no borramos nada. Podrían ser valores del usuario o del
                // fabricante, y la interfaz solo debe deshacer lo que escribió GearShift.
                error = L.Tr("No hay un respaldo de GearShift para este dispositivo; no se cambió nada.");
                return false;
            }

            var msiPath = $@"{device.RegistryPath}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
            var affPath = $@"{device.RegistryPath}\Device Parameters\Interrupt Management\Affinity Policy";

            using (var msiKey = Registry.LocalMachine.OpenSubKey(msiPath, true))
            {
                if (msiKey is not null)
                {
                    if (entry.MsiKeyExisted)
                        msiKey.SetValue("MSISupported", entry.MsiSupported ? 1 : 0, RegistryValueKind.DWord);
                    else
                        msiKey.DeleteValue("MSISupported", false);
                }
            }

            using (var affKey = Registry.LocalMachine.OpenSubKey(affPath, true))
            {
                if (affKey is not null)
                {
                    if (entry.PolicyExisted)
                        affKey.SetValue("DevicePolicy", entry.DevicePolicy, RegistryValueKind.DWord);
                    else
                        affKey.DeleteValue("DevicePolicy", false);

                    if (entry.AffinityMask > 0)
                        affKey.SetValue("AssignmentSetOverride", BitConverter.GetBytes(entry.AffinityMask), RegistryValueKind.Binary);
                    else
                        affKey.DeleteValue("AssignmentSetOverride", false);
                }
            }

            dict.Remove(device.InstanceId);
            SaveJsonDictAtomic(IrqBackupFile, dict);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public List<NicRssInfo> GetNicRssInfo()
    {
        var result = new List<NicRssInfo>();
        var ps = "Get-NetAdapterRss -ErrorAction SilentlyContinue | Select-Object Name,InterfaceDescription,Enabled,NumberOfReceiveQueues,BaseProcessorNumber,MaxProcessorNumber | ConvertTo-Json -Compress";
        var res = ShellRunner.PowerShell(ps);
        if (!res.ok || string.IsNullOrWhiteSpace(res.stdout)) return result;

        try
        {
            using var doc = JsonDocument.Parse(res.stdout.Trim());
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                    result.Add(ParseRssElement(el));
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                result.Add(ParseRssElement(doc.RootElement));
            }
        }
        catch { }

        return result;
    }

    public bool AlignNicRss(NicRssInfo nic, int baseCore, int maxQueues, out string message)
    {
        var safeBase = Math.Clamp(baseCore, 0, Math.Max(0, Environment.ProcessorCount - 1));
        var safeQueues = Math.Clamp(maxQueues, 1, Math.Max(1, Environment.ProcessorCount - safeBase));
        var maxCore = Math.Min(Environment.ProcessorCount - 1, safeBase + safeQueues - 1);

        var safeName = nic.AdapterName.Replace("'", "''");

        // Guardamos el respaldo antes de tocar la NIC. Si falla, no aplicamos nada.
        try
        {
            Directory.CreateDirectory(AppDataPaths.SharedDirectory);
            if (!TryLoadJsonDict<RssBackupEntry>(RssBackupFile, out var backups, out var readError))
            {
                message = L.Tr("El respaldo RSS no es válido; no se cambió nada: {0}", readError);
                return false;
            }
            if (!backups.ContainsKey(nic.AdapterName))
            {
                backups[nic.AdapterName] = new RssBackupEntry
                {
                    Enabled = nic.RssEnabled,
                    BaseProcessorNumber = nic.BaseProcessorNumber,
                    MaxProcessorNumber = nic.MaxProcessorNumber,
                    MaxProcessors = Math.Max(1, nic.MaxProcessors)
                };
                SaveJsonDictAtomic(RssBackupFile, backups);
            }
        }
        catch (Exception ex)
        {
            message = L.Tr("No se pudo guardar el respaldo RSS; no se cambió nada: {0}", ex.Message);
            return false;
        }

        var cmd = $"Enable-NetAdapterRss -Name '{safeName}' -ErrorAction SilentlyContinue; " +
                  $"Set-NetAdapterRss -Name '{safeName}' -BaseProcessorNumber {safeBase} -MaxProcessorNumber {maxCore} -MaxProcessors {safeQueues}";
        var res = ShellRunner.PowerShell(cmd);
        message = res.ok
            ? L.Tr("RSS de '{0}' alineado a CPU {1}–{2} ({3} colas).", nic.AdapterName, safeBase, maxCore, safeQueues)
            : (string.IsNullOrWhiteSpace(res.msg) ? L.Tr("No se pudo aplicar Set-NetAdapterRss.") : res.msg);
        return res.ok;
    }

    public bool ResetNicRss(string adapterName, out string message)
    {
        var backups = LoadJsonDict<RssBackupEntry>(RssBackupFile);
        if (!backups.TryGetValue(adapterName, out var prev))
        {
            message = L.Tr("No hay respaldo RSS previo para '{0}'.", adapterName);
            return false;
        }

        var safeName = adapterName.Replace("'", "''");
        var cmd = prev.Enabled
            ? $"Enable-NetAdapterRss -Name '{safeName}' -ErrorAction SilentlyContinue; " +
              $"Set-NetAdapterRss -Name '{safeName}' -BaseProcessorNumber {prev.BaseProcessorNumber} -MaxProcessorNumber {Math.Max(prev.BaseProcessorNumber, prev.MaxProcessorNumber)} -MaxProcessors {Math.Max(1, prev.MaxProcessors)}"
            : $"Disable-NetAdapterRss -Name '{safeName}' -ErrorAction SilentlyContinue";

        var res = ShellRunner.PowerShell(cmd);
        if (res.ok)
        {
            backups.Remove(adapterName);
            try { SaveJsonDictAtomic(RssBackupFile, backups); } catch { }
        }
        message = res.ok
            ? L.Tr("RSS de '{0}' restaurado a su configuración previa.", adapterName)
            : (string.IsNullOrWhiteSpace(res.msg) ? L.Tr("No se pudo restaurar RSS.") : res.msg);
        return res.ok;
    }

    public (int Restored, int Failed) RestoreAllStored(Action<string>? log = null)
    {
        var restored = 0;
        var failed = 0;

        var irqDict = LoadJsonDict<IrqBackupEntry>(IrqBackupFile);
        foreach (var (instanceId, entry) in irqDict.ToList())
        {
            var dev = new PciInterruptDevice { InstanceId = instanceId, RegistryPath = entry.RegistryPath };
            if (ResetInterruptPolicy(dev, out var err))
            {
                restored++;
                log?.Invoke(L.Tr("[IRQ] Restaurado {0}.", instanceId));
            }
            else
            {
                failed++;
                log?.Invoke(L.Tr("[IRQ] Error al restaurar {0}: {1}", instanceId, err));
            }
        }

        var rssDict = LoadJsonDict<RssBackupEntry>(RssBackupFile);
        foreach (var adapterName in rssDict.Keys.ToList())
        {
            if (ResetNicRss(adapterName, out var msg))
            {
                restored++;
                log?.Invoke(L.Tr("[RSS] {0}", msg));
            }
            else
            {
                failed++;
                log?.Invoke(L.Tr("[RSS] Error: {0}", msg));
            }
        }

        return (restored, failed);
    }

    // Asigna MSI/MSI-X y núcleos dedicados (evitando Core 0) a GPU, USB/xHCI y Red.
    public (int Applied, int Failed) AutoOptimizeInterrupts(CpuTopologyInfo topo, BackupService backup, out string message)
    {
        var devices = EnumeratePciDevices()
            .Where(d => d.Category is "GPU" or "USB / xHCI" or "Red")
            .ToList();

        if (devices.Count == 0)
        {
            message = L.Tr("No se detectaron dispositivos GPU, USB/xHCI o Red para optimizar.");
            return (0, 0);
        }

        var candidateCores = GetPreferredNonZeroCores(topo);
        var applied = 0;
        var failed = 0;
        var skipped = 0;
        var idx = 0;

        foreach (var dev in devices)
        {
            // MSI en un dispositivo que no lo soporta puede romper USB o red. En automático
            // no lo intentamos.
            if (!dev.MsiSupported)
            {
                skipped++;
                continue;
            }

            var core = candidateCores[idx % candidateCores.Count];
            idx++;
            if (ApplyInterruptPolicy(dev, enableMsi: true, 1L << core, backup, out _))
                applied++;
            else
                failed++;
        }

        message = failed == 0
            ? (skipped > 0
                ? L.Tr("MSI/MSI-X y afinidad optimizados en {0} dispositivos fuera del núcleo 0; {1} sin soporte MSI omitidos. Reinicia para aplicar.", applied, skipped)
                : L.Tr("MSI/MSI-X y afinidad optimizados en {0} dispositivos fuera del núcleo 0. Reinicia para aplicar.", applied))
            : L.Tr("Optimizados {0} dispositivos ({1} con error, {2} omitidos). Reinicia para aplicar los cambios.", applied, failed, skipped);
        return (applied, failed);
    }

    public (int Restored, int Failed) RestoreAllIrqPolicies(out string message)
    {
        var irqDict = LoadJsonDict<IrqBackupEntry>(IrqBackupFile);
        if (irqDict.Count == 0)
        {
            message = L.Tr("No hay respaldos de IRQ/MSI-X guardados para restaurar.");
            return (0, 0);
        }

        var restored = 0;
        var failed = 0;
        foreach (var (instanceId, entry) in irqDict.ToList())
        {
            var dev = new PciInterruptDevice { InstanceId = instanceId, RegistryPath = entry.RegistryPath };
            if (ResetInterruptPolicy(dev, out _))
                restored++;
            else
                failed++;
        }

        message = failed == 0
            ? L.Tr("Restaurada la política IRQ/MSI-X de {0} dispositivos. Reinicia para aplicar.", restored)
            : L.Tr("Restaurados {0} dispositivos IRQ/MSI-X ({1} con error).", restored, failed);
        return (restored, failed);
    }

    public (int Aligned, int Failed) AutoAlignAllNicRss(CpuTopologyInfo topo, out string message)
    {
        var nics = GetNicRssInfo();
        if (nics.Count == 0)
        {
            message = L.Tr("No se detectaron adaptadores de red compatibles con RSS.");
            return (0, 0);
        }

        var logical = Math.Max(1, topo.LogicalProcessors);
        var baseCore = logical >= 4 ? 2 : (logical >= 2 ? 1 : 0);
        var available = Math.Max(1, logical - baseCore);
        var queues = logical >= 8
            ? Math.Min(4, Math.Min(available, Math.Max(2, topo.PhysicalCores / 2)))
            : Math.Min(2, available);

        var aligned = 0;
        var failed = 0;
        foreach (var nic in nics)
        {
            if (AlignNicRss(nic, baseCore, queues, out _))
                aligned++;
            else
                failed++;
        }

        var maxCore = Math.Min(logical - 1, baseCore + queues - 1);
        message = aligned > 0
            ? L.Tr("RSS alineado en {0} adaptador(es) a CPU {1}–{2} ({3} colas).", aligned, baseCore, maxCore, queues)
            : L.Tr("No se pudo alinear RSS en los adaptadores detectados (puede requerir permisos de administrador o soporte del driver).");
        return (aligned, failed);
    }

    private static List<int> GetPreferredNonZeroCores(CpuTopologyInfo topo)
    {
        var mask = topo.PCoresMask & topo.NoSmtMask;
        if (mask == 0) mask = topo.NoSmtMask;
        if (mask == 0) mask = topo.AllMask;

        var cores = new List<int>();
        var total = Math.Clamp(topo.LogicalProcessors, 1, 64);
        for (var i = 1; i < total; i++)
        {
            if ((mask & (1L << i)) != 0)
                cores.Add(i);
        }

        if (cores.Count == 0)
        {
            for (var i = 1; i < total; i++)
                cores.Add(i);
        }

        if (cores.Count == 0)
            cores.Add(0);

        return cores;
    }

    private static void SaveJsonDictAtomic<T>(string path, Dictionary<string, T> dict)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = true });
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        if (File.Exists(path))
            File.Replace(tmp, path, null, ignoreMetadataErrors: true);
        else
            File.Move(tmp, path);
    }

    private static Dictionary<string, T> LoadJsonDict<T>(string path)
    {
        return TryLoadJsonDict<T>(path, out var dict, out _) ? dict : new();
    }

    private static bool TryLoadJsonDict<T>(string path, out Dictionary<string, T> dict, out string error)
    {
        dict = new();
        error = "";
        if (!File.Exists(path)) return true;
        try
        {
            dict = JsonSerializer.Deserialize<Dictionary<string, T>>(File.ReadAllText(path)) ?? new();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            dict = new();
            return false;
        }
    }

    private static NicRssInfo ParseRssElement(JsonElement el) => new()
    {
        AdapterName = el.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "",
        InterfaceDescription = el.TryGetProperty("InterfaceDescription", out var d) ? d.GetString() ?? "" : "",
        RssEnabled = el.TryGetProperty("Enabled", out var en) && en.ValueKind == JsonValueKind.True,
        MaxProcessors = el.TryGetProperty("NumberOfReceiveQueues", out var q) && q.TryGetInt32(out var qi) ? qi : 2,
        BaseProcessorNumber = el.TryGetProperty("BaseProcessorNumber", out var b) && b.TryGetInt32(out var bi) ? bi : 0,
        MaxProcessorNumber = el.TryGetProperty("MaxProcessorNumber", out var m) && m.TryGetInt32(out var mi) ? mi : 1
    };

    public void Dispose()
    {
        // Espera a que termine cualquier muestreo en curso antes de liberar los contadores:
        // NextValue() sobre un contador liberado lanzaría ObjectDisposedException.
        lock (_sampleSync)
        {
            _dpcPercent?.Dispose();
            _irqPercent?.Dispose();
            _dpcsPerSec?.Dispose();
            _dpcPercent = null;
            _irqPercent = null;
            _dpcsPerSec = null;
        }
    }
}
