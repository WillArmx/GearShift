using System;
using Microsoft.Win32;
using GearShift.Models;
using GearShift.Services;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Tweaks;

public static partial class TweakCatalog
{
    private static Tweak MmcssNetworkThrottlingTweak() => RegToggle(
        "net.mmcss_throttling_off",
        "Desactivar limitación de red multimedia (MMCSS) y priorizar juegos",
        "Establece NetworkThrottlingIndex=0xFFFFFFFF, SystemResponsiveness=10 y prioridad alta para juegos en MMCSS, reduciendo jitter de red y micro-tirones.",
        TweakCategory.Red,
        RiskLevel.Seguro,
        true,
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord, 10),
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 10, RegistryValueKind.DWord, 20),
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority", 8, RegistryValueKind.DWord, 8),
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority", 6, RegistryValueKind.DWord, 2),
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category", "High", RegistryValueKind.String, "Medium"),
        (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "SFIO Priority", "High", RegistryValueKind.String, "Normal"));

    private static Tweak TcpLowLatencyTweak() => new()
    {
        Id = "net.tcp_low_latency",
        Name = "Pila TCP/IP de baja latencia (Nagle / ACK inmediato)",
        Description = "Configura TcpAckFrequency=1, TCPNoDelay=1 y TcpDelAckTicks=0 en las interfaces de red físicas activas para reducir la latencia de paquetes en juegos en línea.",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "Respalda los valores originales de cada interfaz activa antes de aplicar. Reversible con un clic.",
        Apply = _ =>
        {
            var result = TcpLatencyService.Apply();
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = TcpLatencyService.Restore();
            return new(result.Success, result.Message);
        },
        HasCustomRestoreData = () => TcpLatencyService.HasRestoreData,
        Detect = _ => TcpLatencyService.DetectApplied()
    };

    private static Tweak NicLowLatencyTweak() => new()
    {
        Id = "net.nic_low_latency",
        Name = "Adaptador de red: desactivar ahorro de energía (avanzado)",
        Description = "Desactiva Energy-Efficient Ethernet (EEE), ahorro de energía (PowerSaveMode/ULPMode), GigaLite y GreenEthernet en adaptadores Ethernet activos. Reduce microcortes de latencia y evita bajadas de enlace por ahorro de energía sin tocar Flow Control, Interrupt Moderation ni offloads (no reduce el caudal).",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        Reversible = true,
        Notes = "Depende del controlador del adaptador. Los adaptadores Wi-Fi no se tocan: ahí el ajuste puede bajar la velocidad y causar cortes. Guarda los valores originales por adaptador y propiedad. Puede requerir reiniciar el adaptador o Windows.",
        Apply = _ =>
        {
            var result = NetworkAdapterTuningService.ApplyLowLatency();
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = NetworkAdapterTuningService.Restore();
            return new(result.Success, result.Message);
        },
        HasCustomRestoreData = () => NetworkAdapterTuningService.HasRestoreData,
        Detect = _ => NetworkAdapterTuningService.DetectApplied()
    };

    private static Tweak DownloadSpeedTweak() => new()
    {
        Id = "net.download_speed",
        Name = "Maximizar velocidad de descarga (TCP y búferes de recepción)",
        Description = "Deja la ventana de recepción TCP en ajuste automático normal y amplía los búferes de recepción de los adaptadores físicos activos al máximo admitido por el controlador. Reduce pérdidas de paquetes y ayuda en descargas sostenidas; reversible.",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Seguro,
        Recommended = true,
        Reversible = true,
        Notes = "No supera el límite de tu plan de Internet ni mejora la cobertura Wi-Fi: depende del router, del servidor y del controlador de red. Guarda los valores originales de cada adaptador y plantilla TCP para revertirlo con exactitud. Si un adaptador no expone búferes configurables, se omite. Para la subida usa el ajuste de velocidad de subida.",
        Apply = _ =>
        {
            var result = NetworkSpeedService.Apply(NetworkSpeedService.Direction.Download);
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = NetworkSpeedService.Restore(NetworkSpeedService.Direction.Download);
            return new(result.Success, result.Message);
        },
        HasCustomRestoreData = () => NetworkSpeedService.HasRestoreData(NetworkSpeedService.Direction.Download),
        Detect = _ => NetworkSpeedService.DetectApplied(NetworkSpeedService.Direction.Download)
    };

    private static Tweak UploadSpeedTweak() => new()
    {
        Id = "net.upload_speed",
        Name = "Maximizar velocidad de subida (búferes de transmisión y QoS)",
        Description = "Amplía los búferes de transmisión de los adaptadores físicos activos al máximo admitido por el controlador y elimina la reserva de ancho de banda QoS (NonBestEffortLimit=0) para que las subidas y envíos sostengan más caudal. No desactiva Flow Control ni offloads; reversible.",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Seguro,
        Recommended = true,
        Reversible = true,
        Notes = "No supera la tasa de subida contratada ni mejora la cobertura Wi-Fi: depende del router, del servidor y del controlador de red. Guarda los valores originales de cada adaptador y de la directiva QoS para revertirlo con exactitud. Si un adaptador no expone búferes de transmisión configurables, se omite.",
        Apply = _ =>
        {
            var result = NetworkSpeedService.Apply(NetworkSpeedService.Direction.Upload);
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = NetworkSpeedService.Restore(NetworkSpeedService.Direction.Upload);
            return new(result.Success, result.Message);
        },
        HasCustomRestoreData = () => NetworkSpeedService.HasRestoreData(NetworkSpeedService.Direction.Upload),
        Detect = _ => NetworkSpeedService.DetectApplied(NetworkSpeedService.Direction.Upload)
    };
}
