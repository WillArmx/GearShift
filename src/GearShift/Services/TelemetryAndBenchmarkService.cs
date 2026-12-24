using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using GearShift.Models;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed record BottleneckSnapshot(
    double CpuPercent,
    double? GpuPercent,
    double DpcPercent,
    double InterruptPercent,
    double DpcsPerSec,
    long StandbyMb,
    long FreeMb,
    string BottleneckSource)
{
    public string BottleneckVerdict => LocalizationService.Tr(BottleneckSource);
    public string GpuLoadText => GpuPercent.HasValue ? $"{GpuPercent.Value:0.0}%" : LocalizationService.Tr("N/D");
}

public sealed record BenchmarkSession(
    string Label,
    DateTime CapturedAt,
    int SampleCount,
    double AvgCpuPercent,
    double? AvgGpuPercent,
    double AvgDpcPercent,
    double P99DpcPercent,
    double AvgStandbyMb,
    double AvgFreeMb,
    double TimerWakeAvgMs,
    double TimerWakeP99Ms,
    double TimerWakeMaxMs);

public sealed class AutopilotReport
{
    public int Score { get; }
    public ProfileKind RecommendedKind { get; }
    public string RecommendedProfileName { get; }
    private readonly string _recommendedReasonSource;
    private readonly string _hardwareSummarySource;
    private readonly List<(string Template, object?[] Args)> _findingSources;

    public AutopilotReport(
        int score,
        ProfileKind recommendedKind,
        string recommendedProfileName,
        string recommendedReason,
        string hardwareSummary,
        List<(string Template, object?[] Args)> findings)
    {
        Score = score;
        RecommendedKind = recommendedKind;
        RecommendedProfileName = recommendedProfileName;
        _recommendedReasonSource = recommendedReason;
        _hardwareSummarySource = hardwareSummary;
        _findingSources = findings;
    }

    public string RecommendedReason => LocalizationService.Tr(_recommendedReasonSource);
    public string HardwareSummary => _hardwareSummarySource;
    public IReadOnlyList<string> Findings => _findingSources
        .Select(f => LocalizationService.Tr(f.Template, f.Args))
        .ToList();
}

// Diagnóstico Autopilot, telemetría real (CPU, GPU cuando NVAPI está disponible, DPC/ISR y RAM)
// y Benchmark A/B basado únicamente en métricas medibles sin estimaciones sintéticas de FPS.
public static class TelemetryAndBenchmarkService
{
    public static BottleneckSnapshot CaptureBottleneckSample(
        double? cpuPercent,
        double? gpuPercent,
        DpcSample dpc,
        MemoryListSnapshot memList)
    {
        var cpu = Math.Round(cpuPercent ?? 0, 1);
        double? gpu = gpuPercent.HasValue ? Math.Round(gpuPercent.Value, 1) : null;

        string verdict;
        if (dpc.DpcTimePercent + dpc.InterruptTimePercent >= 3.5)
            verdict = "Latencia DPC/ISR elevada (revisa drivers, red o Interrupt Affinity).";
        else if (gpu.HasValue && gpu.Value >= 92 && cpu < 75)
            verdict = "Carga alta en GPU (escenario limitado por GPU).";
        else if (cpu >= 85 && (!gpu.HasValue || gpu.Value < 80))
            verdict = "Carga alta en CPU (revisa procesos en segundo plano, Turbo o afinidad).";
        else if (memList.Supported && memList.FreeMb < 512 && memList.StandbyMb > 4096)
            verdict = "RAM libre baja con Standby alta (puede provocar paginación o micro-tirones).";
        else
            verdict = "Sin cuellos de botella medibles en esta muestra.";

        return new BottleneckSnapshot(
            cpu,
            gpu,
            Math.Round(dpc.DpcTimePercent, 2),
            Math.Round(dpc.InterruptTimePercent, 2),
            Math.Round(dpc.DpcsPerSec, 0),
            memList.StandbyMb,
            memList.FreeMb,
            verdict);
    }

    public static BenchmarkSession BuildSession(
        string label,
        IReadOnlyList<BottleneckSnapshot> samples,
        IReadOnlyList<double> timerWakeSamplesMs)
    {
        var sortedDpc = samples.Select(s => s.DpcPercent).OrderBy(x => x).ToList();
        var p99Dpc = sortedDpc.Count == 0
            ? 0
            : sortedDpc[Math.Clamp((int)Math.Ceiling(sortedDpc.Count * 0.99) - 1, 0, sortedDpc.Count - 1)];

        var sortedTimer = timerWakeSamplesMs.OrderBy(x => x).ToList();
        var timerAvg = sortedTimer.Count == 0 ? 0 : Math.Round(sortedTimer.Average(), 2);
        var timerMax = sortedTimer.Count == 0 ? 0 : Math.Round(sortedTimer[^1], 2);
        var timerP99 = sortedTimer.Count == 0
            ? 0
            : Math.Round(sortedTimer[Math.Clamp((int)Math.Ceiling(sortedTimer.Count * 0.99) - 1, 0, sortedTimer.Count - 1)], 2);

        if (samples.Count == 0)
            return new BenchmarkSession(label, DateTime.Now, 0, 0, null, 0, 0, 0, 0, timerAvg, timerP99, timerMax);

        var gpuSamples = samples.Where(s => s.GpuPercent.HasValue).Select(s => s.GpuPercent!.Value).ToList();
        double? avgGpu = gpuSamples.Count > 0 ? Math.Round(gpuSamples.Average(), 1) : null;

        return new BenchmarkSession(
            label,
            DateTime.Now,
            samples.Count,
            Math.Round(samples.Average(s => s.CpuPercent), 1),
            avgGpu,
            Math.Round(samples.Average(s => s.DpcPercent), 2),
            Math.Round(p99Dpc, 2),
            Math.Round(samples.Average(s => s.StandbyMb), 0),
            Math.Round(samples.Average(s => s.FreeMb), 0),
            timerAvg,
            timerP99,
            timerMax);
    }

    public static AutopilotReport RunAutopilotDiagnostic(
        SystemSnapshot sys,
        CpuTopologyInfo topo,
        MemoryListSnapshot memList,
        DpcSample dpc,
        bool isLaptop,
        int appliedTweaksCount)
    {
        var findings = new List<(string Template, object?[] Args)>();
        var score = 55;

        findings.Add(("CPU: {0} ({1})", new object?[] { sys.Cpu, topo.SummaryText }));
        if (topo.IsHybrid || topo.IsDualCcd)
            findings.Add(("Topología asimétrica detectada: conviene fijar juegos a P-Cores o CCD0 (3D V-Cache).", Array.Empty<object?>()));

        if (memList.Supported && memList.StandbyMb > 2048)
            findings.Add(("Standby List alta ({0:N0} MB): revisa el Vigilante Standby si notas tirones por falta de RAM libre.", new object?[] { memList.StandbyMb }));
        else
            score += 10;

        if (dpc.DpcTimePercent + dpc.InterruptTimePercent <= 2.0)
        {
            score += 15;
            findings.Add(("Latencia DPC/ISR saludable ({0:F2}% / {1:F2}%).", new object?[] { dpc.DpcTimePercent, dpc.InterruptTimePercent }));
        }
        else
        {
            findings.Add(("Latencia DPC/ISR algo alta ({0:F2}%): revisa drivers o Interrupt Affinity.", new object?[] { dpc.DpcTimePercent }));
        }

        if (appliedTweaksCount >= 6) score += 15;
        else findings.Add(("Solo {0} ajustes de sistema aplicados; hay margen de mejora.", new object?[] { appliedTweaksCount }));

        var gameFolders = DefenderAndStorageService.DetectGameFolders();
        var unexcluded = gameFolders.Count(f => !f.IsExcludedInDefender);
        if (unexcluded > 0)
            findings.Add(("{0} carpeta(s) de juegos sin exclusión en Defender.", new object?[] { unexcluded }));
        else if (gameFolders.Count > 0)
            score += 5;

        var recKind = isLaptop ? ProfileKind.Portatil : ProfileKind.Gaming;
        var recName = isLaptop
            ? "Portátil Optimizado"
            : (dpc.DpcTimePercent > 2.5 ? "Gaming Baja Latencia" : "Gaming y Rendimiento");
        var recReason = isLaptop
            ? "Mejora respuesta, RAM y fluidez cuidando la batería."
            : "Prioriza juegos, baja latencia y respuesta del sistema según tu hardware.";

        return new AutopilotReport(
            Math.Clamp(score, 0, 100),
            recKind,
            recName,
            recReason,
            $"{topo.SummaryText} · {sys.Ram} · {sys.Gpu}",
            findings);
    }

    public static void ExportCommunityProfile(string path, AppSettings settings, IEnumerable<string> appliedTweakIds)
    {
        var payload = new
        {
            GearShiftVersion = AppVersionInfo.CurrentString,
            ExportedAt = DateTime.Now,
            settings.TurboEnabled,
            settings.RevLimiterEnabled,
            settings.RamAutoEnabled,
            settings.RamMinAvailableMb,
            settings.RamMaxUsedPercent,
            settings.RamIntervalSeconds,
            settings.Win32PriorityPreset,
            settings.ProcessRules,
            AppliedTweaks = appliedTweakIds.ToList()
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }
}
