using System.Collections.Generic;
using System.Linq;
using GearShift.Models;
using GearShift.Services;

namespace GearShift.Tweaks;

public static class ProfileCatalog
{
    private static bool Baseline(Tweak tweak)
        => tweak.Category != TweakCategory.Debloat
           && tweak.Recommended
           && tweak.Risk == RiskLevel.Seguro;

    private static bool LaptopPerformance(Tweak tweak)
        => tweak.Id is
            "perf.visual_effects"
            or "perf.menu_delay"
            or "perf.startup_delay"
            or "perf.browser_background"
            or "gaming.game_mode"
            or "gaming.disable_game_dvr"
            or "gaming.windowed_optimizations"
            or "gaming.usb_input_power_off"
            or "net.mmcss_throttling_off";

    private static bool GamingPerformance(Tweak tweak, SystemSnapshot system)
    {
        var hasNvidia = system.Gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);

        // Los ajustes avanzados de Gaming (p. ej. desactivar las optimizaciones de pantalla completa)
        // rompen superposiciones y capturas: no se marcan solos para no afectar el uso diario.
        if (tweak.Category == TweakCategory.Gaming)
        {
            if ((tweak.Id is "gaming.nvidia_telemetry" or "gaming.nvidia_per_core_dpc") && !hasNvidia)
                return false;
            // HAGS depende del controlador y del juego: en algunos equipos provoca micro-tirones.
            // No se marca solo; el usuario lo activa a mano y lo revierte si le va peor.
            if (tweak.Id == "gaming.hags") return false;
            return tweak.Risk != RiskLevel.Avanzado;
        }

        // En red solo entran los ajustes moderados. Los avanzados (por ejemplo el de la NIC)
        // dependen del adaptador y no deben marcarse solos en un perfil general.
        if (tweak.Category == TweakCategory.Red)
            return tweak.Risk != RiskLevel.Avanzado;

        if (tweak.Category != TweakCategory.Rendimiento)
            return false;

        return tweak.Id switch
        {
            "perf.visual_effects" => true,
            "perf.menu_delay" => true,
            "perf.startup_delay" => true,
            "perf.background_apps" => true,
            "perf.browser_background" => true,
            "perf.power_throttling" => true,
            "perf.win32_priority" => true,
            // Desactivar la compresión de memoria puede aumentar la paginación si la RAM se
            // llena. No se aplica en un perfil de un clic: solo a mano.
            "perf.power_plan_high" => !system.IsLaptop,
            _ => false
        };
    }



    // Ajustes que un perfil de un clic nunca debe marcar: reducen la seguridad (HVCI), dependen del
    // hardware/driver (NIC, MSI Mode), desactivan hibernación o degradan la búsqueda diaria.
    private static readonly HashSet<string> ManualOnlyIds = new()
    {
        "perf.memory_integrity_off",
        "net.nic_low_latency",
        "perf.search_indexing_pause",
        "gaming.gpu_msi_mode",
        "perf.hibernation_off",
        // NDU afecta a las estadísticas de uso de datos: se deja como ajuste manual.
        "gaming.disable_ndu",
        // Agrupar svchost reduce el aislamiento entre servicios y no aporta FPS medibles:
        // queda como ajuste manual, fuera de los perfiles de un clic.
        "perf.svchost_split_threshold"
    };

    private static bool Advanced(Tweak tweak)
        => tweak.Category != TweakCategory.Debloat && !ManualOnlyIds.Contains(tweak.Id);

    public static IReadOnlyList<ProfileDefinition> All { get; } = new List<ProfileDefinition>
    {
        new(
            ProfileKind.Basico,
            "Básico",
            "Selección conservadora: privacidad y ajustes seguros recomendados para el uso diario.",
            (t, _) => Baseline(t)),

        new(
            ProfileKind.Portatil,
            "Portátil",
            "Optimizado para portátiles: mejora respuesta, RAM y juegos sin forzar el plan Alto rendimiento ni sacrificar batería.",
            (t, _) => Baseline(t) || LaptopPerformance(t)),

        new(
            ProfileKind.Gaming,
            "Gaming",
            "Prioriza juegos: Modo Juego, captura en segundo plano, ajustes de CPU, memoria y latencia. HAGS y la desactivación de compresión de memoria quedan fuera de la selección automática porque dependen del equipo y pueden causar tirones; actívalos a mano si los necesitas. Los ajustes avanzados no se marcan solos.",
            (t, s) => Baseline(t) || GamingPerformance(t, s)),

        new(
            ProfileKind.Avanzado,
            "Avanzado",
            "Selecciona todos los tweaks disponibles excepto Debloat y acciones puntuales; incluye ajustes moderados y avanzados que requieren criterio. Quedan fuera los que reducen la seguridad o dependen del hardware (integridad de memoria, modo de baja latencia de la red y pausa de la indexación): márcalos a mano si los necesitas.",
            (t, _) => Advanced(t)),
    };

    public static ProfileDefinition Get(ProfileKind kind) => All.First(p => p.Kind == kind);

    public static ProfileKind Suggest(SystemSnapshot system)
        => system.IsLaptop ? ProfileKind.Portatil : ProfileKind.Basico;
}

public static class DebloatProfileCatalog
{
    private static readonly HashSet<string> MinimoIds = new()
    {
        "debloat.clipchamp",
        "debloat.bing_news",
        "debloat.bing_weather",
        "debloat.solitaire",
        "debloat.feedback_hub",
        "debloat.getstarted",
        "debloat.devhome",
        "debloat.copilot_consumer",
        "debloat.3dviewer",
        "debloat.3dbuilder",
        "debloat.mixed_reality",
        "debloat.people",
        "debloat.skype",
        "debloat.maps",
        "debloat.officehub",
        "debloat.cortana",
        "debloat.mobile_plans",
        "debloat.print3d",
        "debloat.wallet",
        "debloat.network_speed_test",
        "debloat.widgets",
        "debloat.edge_policies"
    };

    private static readonly HashSet<string> ModeradoIds = new(MinimoIds)
    {
        "debloat.todos",
        "debloat.powerautomate",
        "debloat.your_phone",
        "debloat.quickassist",
        "debloat.get_help",
        "debloat.teams_consumer",
        "debloat.whiteboard",
        "debloat.journal",
        "debloat.movies_tv",
        "debloat.outlook",
        "debloat.sound_recorder",
        "debloat.alarms",
        "debloat.mail_calendar",
        "debloat.teams_new",
        "debloat.microsoft_family"
    };

    public static IReadOnlyList<DebloatProfileDefinition> All { get; } = new List<DebloatProfileDefinition>
    {
        new(
            DebloatProfileKind.Minimo,
            "Mínimo",
            "Para uso casual: retira promociones, Widgets y utilidades opcionales poco habituales. Conserva herramientas cotidianas, Xbox y OneDrive.",
            tweak => tweak.Category == TweakCategory.Debloat && MinimoIds.Contains(tweak.Id)),

        new(
            DebloatProfileKind.Moderado,
            "Moderado",
            "Para gaming: amplía la limpieza de apps de consumo y colaboración, pero conserva Xbox, Gaming Services, accesorios y OneDrive.",
            tweak => tweak.Category == TweakCategory.Debloat && ModeradoIds.Contains(tweak.Id)),

        new(
            DebloatProfileKind.Todo,
            "Todo",
            "Para entusiastas: selecciona todas las operaciones Debloat, incluidos Xbox/Gaming Services, servicios Xbox y OneDrive. Puede afectar Game Pass, sincronización y funciones integradas.",
            tweak => tweak.Category == TweakCategory.Debloat)
    };

    public static DebloatProfileDefinition Get(DebloatProfileKind kind) => All.First(p => p.Kind == kind);
}
