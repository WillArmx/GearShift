using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using GearShift.Models;
using GearShift.Services;

namespace GearShift.Tweaks;

public static partial class TweakCatalog
{
    public static List<Tweak> CreateAll() => new()
    {
        // ===================== Privacidad =====================
        RegToggle("privacy.advertising_id", "Desactivar ID de publicidad", "Evita que las apps usen un identificador de publicidad para anuncios personalizados.", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, RegistryValueKind.DWord, 1)),
        RegToggle("privacy.tailored_experiences", "Desactivar experiencias personalizadas", "Desactiva sugerencias/experiencias basadas en datos de diagnóstico.", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, RegistryValueKind.DWord, 1)),
        RegToggle("privacy.activity_history", "Desactivar publicación de historial de actividad", "Impide publicar actividades del usuario; mantiene funcional el historial del portapapeles.", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, RegistryValueKind.DWord, null)),
        RegToggle("privacy.feedback_frequency", "Desactivar solicitudes de comentarios", "Reduce las notificaciones de Feedback/SIUF.", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, RegistryValueKind.DWord, null)),
        RegToggle("privacy.consumer_features", "Desactivar sugerencias y apps promocionadas", "Evita la instalación/recomendación automática de contenido de consumo (Consumer Features).", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1, RegistryValueKind.DWord, 0)),
        RegToggle("privacy.bing_search", "Desactivar búsqueda web/Bing en Inicio", "Limita resultados web en el menú Inicio (sin afectar búsqueda local de archivos).", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, RegistryValueKind.DWord, 0),
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, RegistryValueKind.DWord, 1)),
        RegToggle("privacy.tips_and_suggestions", "Desactivar sugerencias y consejos de Windows", "Reduce tips, sugerencias y contenido recomendado en el sistema.", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338389Enabled", 0, RegistryValueKind.DWord, 1),
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338393Enabled", 0, RegistryValueKind.DWord, 1),
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", 0, RegistryValueKind.DWord, 1)),
        RegToggle("privacy.start_suggestions", "Desactivar recomendaciones en Inicio (Win11)", "Reduce elementos recomendados en el menú Inicio de Windows 11. Requiere 22H2 o posterior.", TweakCategory.Privacidad, RiskLevel.Seguro, false, 22621,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_IrisRecommendations", 0, RegistryValueKind.DWord, 1),
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\Explorer", "HideRecommendedSection", 1, RegistryValueKind.DWord, 0)),
        RegToggle("privacy.search_highlights", "Desactivar aspectos destacados de búsqueda", "Desactiva contenido destacado/dinámico en el cuadro de búsqueda.", TweakCategory.Privacidad, RiskLevel.Seguro, false,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, RegistryValueKind.DWord, 1)),
        RegToggle("privacy.lock_screen_tips", "Desactivar datos curiosos y sugerencias en pantalla de bloqueo", "Evita contenido/tips en la pantalla de bloqueo.", TweakCategory.Privacidad, RiskLevel.Seguro, false,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenOverlayEnabled", 0, RegistryValueKind.DWord, 1),
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-338387Enabled", 0, RegistryValueKind.DWord, 1)),
        DeliveryOptimizationTweak(),
        RegToggle("privacy.windows_ai", "Desactivar Copilot y Click to Do (Win11)", "Desactiva Copilot y las acciones de Click to Do mediante directiva. No afecta a otras funciones de Windows. Requiere 23H2 o posterior.", TweakCategory.Privacidad, RiskLevel.Seguro, false, 22631,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, RegistryValueKind.DWord, null),
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableClickToDo", 1, RegistryValueKind.DWord, null)),

        // ===================== Rendimiento =====================
        VisualEffectsTweak(),
        RegToggle("perf.menu_delay", "Reducir retardo de menús", "Disminuye el retraso al mostrar menús para una sensación más ágil.", TweakCategory.Rendimiento, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Control Panel\Desktop", "MenuShowDelay", "100", RegistryValueKind.String, "400")),
        RegToggle("perf.transparency", "Desactivar efectos de transparencia", "Reduce efectos de transparencia/acrílico para mejorar respuesta en equipos modestos.", TweakCategory.Rendimiento, RiskLevel.Seguro, false,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, RegistryValueKind.DWord, 1)),
        RegToggle("perf.background_apps", "Limitar apps en segundo plano (usuario)", "Reduce la ejecución en segundo plano para apps UWP del usuario actual.", TweakCategory.Rendimiento, RiskLevel.Moderado, false,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, RegistryValueKind.DWord, 0)),
        RegToggle("perf.startup_delay", "Desactivar retraso de inicio de apps", "Elimina el retraso artificial al iniciar aplicaciones tras el arranque.", TweakCategory.Rendimiento, RiskLevel.Seguro, false,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", 0, RegistryValueKind.DWord, null)),
        PowerPlanTweak(),

        // ===================== Gaming =====================
        RegToggle("gaming.game_mode", "Activar Modo Juego", "Habilita el Modo Juego de Windows para priorizar recursos en juegos.", TweakCategory.Gaming, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, RegistryValueKind.DWord, 0),
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\GameBar", "AllowAutoGameMode", 1, RegistryValueKind.DWord, 0)),
        RegToggle("gaming.disable_game_dvr", "Desactivar Game DVR / captura en segundo plano", "Reduce uso de recursos desactivando grabación automática (Game Bar sigue disponible salvo que se desinstale).", TweakCategory.Gaming, RiskLevel.Seguro, false,
            (RegistryHive.CurrentUser, "64", @"System\GameConfigStore", "GameDVR_Enabled", 0, RegistryValueKind.DWord, 1),
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, RegistryValueKind.DWord, 1)),
        HagsTweak(),
        WindowedGameOptimizationsTweak(),
        RegToggle("gaming.mouse_acceleration", "Desactivar aceleración del mouse (Enhance Pointer Precision)", "Mejora la consistencia de entrada en juegos; preferencia personal reversible.", TweakCategory.Gaming, RiskLevel.Seguro, false,
            (RegistryHive.CurrentUser, "64", @"Control Panel\Mouse", "MouseSpeed", "0", RegistryValueKind.String, "1"),
            (RegistryHive.CurrentUser, "64", @"Control Panel\Mouse", "MouseThreshold1", "0", RegistryValueKind.String, "6"),
            (RegistryHive.CurrentUser, "64", @"Control Panel\Mouse", "MouseThreshold2", "0", RegistryValueKind.String, "10")),
        // ===================== Red / latencia =====================
        RegToggle("net.network_throttling", "Desactivar limitación de red de MMCSS", "Cambia NetworkThrottlingIndex, un parámetro de MMCSS. No aumenta la velocidad contratada ni reduce el ping de forma general; requiere pruebas A/B y reinicio.", TweakCategory.Red, RiskLevel.Moderado, false,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord, 10)),
        RegToggle("net.system_responsiveness", "Priorizar primer plano (SystemResponsiveness)", "Reserva menos CPU para tareas de fondo de MMCSS, favoreciendo juegos y multimedia.", TweakCategory.Red, RiskLevel.Moderado, false,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 10, RegistryValueKind.DWord, 20)),
        RegToggle("net.games_mmcss", "Configurar perfil MMCSS Games (categoría Medium)", "Establece prioridad 6 y categoría Medium para la tarea Games. Evita forzar High, que MMCSS reserva para cargas de audio profesional. No garantiza más FPS ni menor ping.", TweakCategory.Red, RiskLevel.Moderado, false,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority", 6, RegistryValueKind.DWord, 2),
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Scheduling Category", "Medium", RegistryValueKind.String, "High")),
        TcpAckTweak(),
        NicLowLatencyTweak(),
        RegToggle("perf.power_throttling", "Desactivar Power Throttling", "Evita que Windows limite la frecuencia de procesos en segundo plano. Mejora consistencia en cargas sostenidas; reversible.", TweakCategory.Rendimiento, RiskLevel.Seguro, true,
            (RegistryHive.LocalMachine, "64", @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1, RegistryValueKind.DWord, 0)),
        RegToggle("perf.win32_priority", "Prioridad de primer plano (Win32PrioritySeparation)", "Ajusta la separación de quantums para favorecer al proceso en primer plano. Reversible.", TweakCategory.Rendimiento, RiskLevel.Moderado, false,
            (RegistryHive.LocalMachine, "64", @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 38, RegistryValueKind.DWord, 2)),

        // ===================== Apariencia / UX =====================
        RegToggle("ui.show_extensions", "Mostrar extensiones de archivo", "Muestra extensiones conocidas en el Explorador (mejora claridad y seguridad).", TweakCategory.Apariencia, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", 0, RegistryValueKind.DWord, 1)),
        RegToggle("ui.show_hidden", "Mostrar archivos ocultos", "Muestra archivos y carpetas ocultos en el Explorador.", TweakCategory.Apariencia, RiskLevel.Seguro, false,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Hidden", 1, RegistryValueKind.DWord, 2)),
        RegToggle("ui.classic_context_menu", "Menú contextual clásico (Windows 11)", "Restaura el menú clásico de clic derecho en Windows 11. No aplica en Windows 10.", TweakCategory.Apariencia, RiskLevel.Seguro, false, 22000,
            (RegistryHive.CurrentUser, "64", @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", "__DEFAULT__", RegistryValueKind.String, null)),
        RegToggle("ui.end_task_taskbar", "Habilitar 'Finalizar tarea' en la barra de tareas (Win11)", "Añade la opción Finalizar tarea al menú contextual de apps en la barra de tareas. Requiere 22H2 o posterior.", TweakCategory.Apariencia, RiskLevel.Seguro, false, 22621,
            (RegistryHive.CurrentUser, "64", @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings", "TaskbarEndTask", 1, RegistryValueKind.DWord, 0)),
        RegToggle("ui.disable_sticky_keys", "Desactivar acceso rápido de Teclas especiales (Sticky Keys)", "Evita la activación accidental de Sticky Keys al pulsar Shift repetidamente.", TweakCategory.Apariencia, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"Control Panel\Accessibility\StickyKeys", "Flags", "506", RegistryValueKind.String, "510")),

        // ===================== Sistema / mantenimiento =====================
        CleanupTempTweak(),
        RestorePointTweak(),
        ServicesTrimTweak(),
        FastStartupTweak(),
        TelemetryTasksTweak(),

        // ===================== Debloat (apps seguras, bajo demanda) =====================
        RemoveAppxTweak("debloat.clipchamp", "Desinstalar Clipchamp", "App de edición preinstalada.", "Clipchamp.Clipchamp"),
        RemoveAppxTweak("debloat.bing_news", "Desinstalar Noticias (Bing)", "App de noticias preinstalada.", "Microsoft.BingNews"),
        RemoveAppxTweak("debloat.bing_weather", "Desinstalar Clima", "App de clima preinstalada.", "Microsoft.BingWeather"),
        RemoveAppxTweak("debloat.solitaire", "Desinstalar Microsoft Solitaire Collection", "Juego preinstalado.", "Microsoft.MicrosoftSolitaireCollection"),
        RemoveAppxTweak("debloat.feedback_hub", "Desinstalar Centro de opiniones", "Feedback Hub; reinstalable si se necesita reportar problemas.", "Microsoft.WindowsFeedbackHub"),
        RemoveAppxTweak("debloat.getstarted", "Desinstalar Tips / Introducción", "Sugerencias y guía inicial.", "Microsoft.Getstarted"),
        RemoveAppxTweak("debloat.todos", "Desinstalar Microsoft To Do", "Tarea personal; reinstalable desde Store.", "Microsoft.Todos"),
        RemoveAppxTweak("debloat.powerautomate", "Desinstalar Power Automate", "Cliente preinstalado; la mayoría de usuarios no lo necesita.", "Microsoft.PowerAutomateDesktop"),
        RemoveAppxTweak("debloat.devhome", "Desinstalar Dev Home (si existe)", "Herramienta para desarrolladores preinstalada en algunos equipos. Requiere 23H2 o posterior.", "Microsoft.Windows.DevHome", RiskLevel.Seguro, 22631),
        RemoveAppxTweak("debloat.copilot_consumer", "Desinstalar app Copilot (consumidor, si existe)", "Desinstala el paquete de app Copilot cuando está presente; no elimina componentes core del sistema. Requiere 22H2 o posterior.", "Microsoft.Copilot", RiskLevel.Seguro, 22621),
        RemoveAppxTweak("debloat.3dviewer", "Desinstalar Visor 3D", "App de visualización 3D preinstalada.", "Microsoft.Microsoft3DViewer"),
        RemoveAppxTweak("debloat.3dbuilder", "Desinstalar 3D Builder", "Editor de objetos 3D heredado; innecesario sin impresión 3D.", "Microsoft.3DBuilder"),
        RemoveAppxTweak("debloat.mixed_reality", "Desinstalar Portal de Realidad Mixta", "Portal de Mixed Reality; innecesario sin visor MR.", "Microsoft.MixedReality.Portal"),
        RemoveAppxTweak("debloat.people", "Desinstalar Contactos (People)", "App de contactos preinstalada.", "Microsoft.People"),
        RemoveAppxTweak("debloat.skype", "Desinstalar Skype (AppX, si existe)", "Versión AppX preinstalada de Skype.", "Microsoft.SkypeApp"),
        RemoveAppxTweak("debloat.maps", "Desinstalar Mapas", "App de mapas preinstalada.", "Microsoft.WindowsMaps"),
        RemoveAppxTweak("debloat.officehub", "Desinstalar hub Microsoft 365 (Office)", "Acceso directo/hub preinstalado; no desinstala Office de escritorio.", "Microsoft.MicrosoftOfficeHub"),
        RemoveAppxTweak("debloat.your_phone", "Desinstalar Enlace Móvil (Phone Link)", "Integración con teléfono; reinstalable si se usa.", "Microsoft.YourPhone"),
        RemoveAppxTweak("debloat.quickassist", "Desinstalar Asistencia rápida", "Herramienta de asistencia remota; reinstalable.", "MicrosoftCorporationII.QuickAssist"),
        RemoveAppxTweak("debloat.camera", "Desinstalar Cámara de Windows", "Aplicación opcional para usar cámaras web; se puede reinstalar desde Microsoft Store.", "Microsoft.WindowsCamera"),
        RemoveAppxTweak("debloat.sticky_notes", "Desinstalar Sticky Notes", "Notas adhesivas de Windows; elimina también los datos locales asociados al paquete.", "Microsoft.MicrosoftStickyNotes"),
        RemoveAppxTweak("debloat.sound_recorder", "Desinstalar Grabadora de sonido", "Grabadora de audio integrada; reinstalable desde Microsoft Store.", "Microsoft.WindowsSoundRecorder"),
        RemoveAppxTweak("debloat.media_player", "Desinstalar Reproductor multimedia", "Reproductor de música y archivos multimedia de Windows.", "Microsoft.ZuneMusic"),
        RemoveAppxTweak("debloat.movies_tv", "Desinstalar Películas y TV", "Reproductor de vídeo heredado de Windows.", "Microsoft.ZuneVideo"),
        RemoveAppxTweak("debloat.get_help", "Desinstalar Obtener ayuda", "Aplicación de soporte de Microsoft; elimínala solo si no la utilizas para asistencia.", "Microsoft.GetHelp", RiskLevel.Moderado),
        RemoveAppxTweak("debloat.outlook", "Desinstalar Outlook (nuevo)", "Cliente Outlook preinstalado; no elimina Outlook clásico ni Microsoft 365 de escritorio.", "Microsoft.OutlookForWindows"),
        RemoveAppxTweak("debloat.whiteboard", "Desinstalar Microsoft Whiteboard", "Pizarra colaborativa opcional.", "Microsoft.Whiteboard"),
        RemoveAppxTweak("debloat.journal", "Desinstalar Microsoft Journal", "Aplicación opcional para notas manuscritas y diario.", "Microsoft.MicrosoftJournal"),
        RemoveAppxTweak("debloat.alarms", "Desinstalar Reloj y alarmas", "Aplicación de reloj, temporizadores y alarmas de Windows.", "Microsoft.WindowsAlarms"),
        RemoveAppxTweak("debloat.paint", "Desinstalar Paint", "Editor de imágenes básico; reinstalable desde Microsoft Store.", "Microsoft.MSPaint", RiskLevel.Moderado),
        RemoveAppxTweak("debloat.cortana", "Desinstalar Cortana (heredado)", "Asistente retirado por Microsoft; el paquete solo permanece en instalaciones antiguas.", "Microsoft.549981C3F5F10"),
        RemoveAppxTweak("debloat.mobile_plans", "Desinstalar Planes móviles", "App de planes de datos móviles; innecesaria en la mayoría de equipos.", "Microsoft.OneConnect"),
        RemoveAppxTweak("debloat.print3d", "Desinstalar Impresión 3D", "Visor e impresión 3D preinstalados; reinstalable desde Microsoft Store.", "Microsoft.Print3D"),
        RemoveAppxTweak("debloat.wallet", "Desinstalar Cartera (Wallet)", "Cartera y NFC heredados; no elimina los pagos del navegador.", "Microsoft.Wallet"),
        RemoveAppxTweak("debloat.network_speed_test", "Desinstalar test de velocidad de red", "Utilidad de medición de red preinstalada en algunas versiones de Windows.", "Microsoft.NetworkSpeedTest"),
        RemoveAppxTweak("debloat.mail_calendar", "Desinstalar Correo y Calendario", "Cliente heredado; el Outlook nuevo lo sustituye. Exporta tus cuentas antes de eliminarlo.", "Microsoft.WindowsCommunicationsApps", RiskLevel.Moderado),
        RemoveAppxTweak("debloat.teams_new", "Desinstalar Microsoft Teams (nuevo)", "Cliente Teams instalado por el usuario o el sistema. No lo elimines si lo usas para trabajo o estudios.", "MSTeams", RiskLevel.Moderado),
        WidgetsRemovalTweak(),
        // Nuevos tweaks de optimación y red
        // LargeSystemCache ya vale 0 en Windows de escritorio: el ajuste solo corrige equipos
        // configurados como servidor de archivos y por eso no se marca en los perfiles.
        RegToggle("perf.large_system_cache_off", "Forzar LargeSystemCache en 0", "Windows de escritorio ya usa caché de archivos normal; este ajuste revierte la caché grande que algunos ajustes de servidor activan. No cambia nada si el valor ya es 0.", TweakCategory.Rendimiento, RiskLevel.Seguro, false,
            (RegistryHive.LocalMachine, "64", @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "LargeSystemCache", 0, RegistryValueKind.DWord, 1)),
        RegToggle("privacy.allow_telemetry_1", "Limitar telemetría AllowTelemetry", "Reduce nivel de datos enviados a Microsoft.", TweakCategory.Privacidad, RiskLevel.Seguro, true,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, RegistryValueKind.DWord, null)),
        XboxAppsTweak(),
        XboxServicesTweak(),
        OneDriveRemovalTweak(),
        RemoveAppxTweak("debloat.teams_consumer", "Desinstalar Teams consumidor", "Elimina el cliente Teams preinstalado en Inicio. No afecta a Teams de escritorio ni a Teams del trabajo.", "MicrosoftTeams"),
        RemoveAppxTweak("debloat.microsoft_family", "Desinstalar Microsoft Family", "App de control parental preinstalada. Si usas límites de tiempo o filtros familiares, no la elimines.", "MicrosoftCorporationII.MicrosoftFamily"),
        // Storage Sense usa la programación y las categorías que ya tenga el usuario; aquí solo
        // se enciende. No borra Descargas ni la Papelera salvo que el usuario lo haya marcado.
        // El identificador se conserva por compatibilidad con los respaldos ya creados.
        RegToggle("system.storage_sense_aggressive", "Activar Storage Sense (limpieza automática)", "Enciende la limpieza automática de Windows con la programación actual del equipo. No activa el borrado de Descargas ni de la Papelera.", TweakCategory.Sistema, RiskLevel.Seguro, true,
            (RegistryHive.CurrentUser, "64", @"SOFTWARE\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy", "01", 1, RegistryValueKind.DWord, 0)),
        RegToggle("perf.disable_memory_compression", "Desactivar compresión de memoria", "Reduce uso de CPU en sistemas con RAM suficiente.", TweakCategory.Rendimiento, RiskLevel.Moderado, false,
            (RegistryHive.LocalMachine, "64", @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisableMemoryCompression", 1, RegistryValueKind.DWord, 0)),
        RegToggle("perf.browser_background", "Desactivar Edge y Chrome en segundo plano", "Impide el inicio anticipado y la ejecución en segundo plano de Edge y Chrome. Reduce RAM y procesos; el navegador puede abrir algo más lento.", TweakCategory.Rendimiento, RiskLevel.Seguro, false,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, RegistryValueKind.DWord, null),
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, RegistryValueKind.DWord, null),
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Google\Chrome", "BackgroundModeEnabled", 0, RegistryValueKind.DWord, null)),
        MemoryIntegrityTweak(),
        SearchIndexingTweak(),

        // ===================== Privacidad, sistema y gaming (ampliación) =====================
        RegToggle("privacy.recall", "Desactivar Recuerdos (Recall) de Windows", "Impide que Windows guarde capturas periódicas de la pantalla para Recall. No afecta a Copilot, al historial del portapapeles ni a la búsqueda. Requiere 24H2 o posterior.", TweakCategory.Privacidad, RiskLevel.Seguro, true, 26100,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, RegistryValueKind.DWord, null)),
        RegToggle("privacy.oobe", "Omitir pantallas de privacidad en cuentas nuevas", "Evita las pantallas de configuración de privacidad al crear una cuenta local o al pasar por la experiencia inicial de este equipo.", TweakCategory.Privacidad, RiskLevel.Seguro, false,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Policies\Microsoft\Windows\OOBE", "DisablePrivacyExperience", 1, RegistryValueKind.DWord, null)),
        RegToggle("system.driver_updates_manual", "Instalar controladores solo a mano (Windows Update)", "Evita que Windows Update sustituya los controladores de GPU, audio y red. Los controladores se instalan desde el fabricante o desde el Administrador de dispositivos.", TweakCategory.Sistema, RiskLevel.Moderado, false,
            (RegistryHive.LocalMachine, "64", @"SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching", "SearchOrderConfig", 0, RegistryValueKind.DWord, null)),
        RegToggle("system.ntfs_last_access_off", "Desactivar registro de último acceso (NTFS)", "Evita una escritura por cada lectura de archivo. Windows 11 ya lo trae desactivado; el ajuste corrige equipos con el valor heredado activado.", TweakCategory.Sistema, RiskLevel.Seguro, false,
            (RegistryHive.LocalMachine, "64", @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisableLastAccessUpdate", unchecked((int)0x80000003), RegistryValueKind.DWord, 0)),
        RegToggle("gaming.fse_off", "Desactivar optimizaciones de pantalla completa (FSE)", "Fuerza el modo exclusivo real en juegos que lo soportan. Puede reducir latencia y tirones, pero rompe la superposición de algunos juegos y capturas.", TweakCategory.Gaming, RiskLevel.Avanzado, false,
            (RegistryHive.CurrentUser, "64", @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", 2, RegistryValueKind.DWord, 0),
            (RegistryHive.CurrentUser, "64", @"System\GameConfigStore", "GameDVR_HonorUserFSEBehaviorMode", 1, RegistryValueKind.DWord, 0),
            (RegistryHive.CurrentUser, "64", @"System\GameConfigStore", "GameDVR_DXGIHonorFSEWindowsCompatible", 1, RegistryValueKind.DWord, 0)),
        new Tweak
        {
            Id = "gaming.global_timer_resolution",
            Name = "Resolución de temporizador global en juegos (Win11 22H2+)",
            Description = "Habilita GlobalTimerResolutionRequests=1 para que las solicitudes de temporizador de alta precisión de un juego se apliquen de forma consistente al sistema. Reduce micro-tirones en algunos juegos; en portátiles puede aumentar ligeramente el consumo en reposo. Requiere reinicio.",
            Category = TweakCategory.Gaming,
            Risk = RiskLevel.Moderado,
            Recommended = false,
            RequiresRestart = true,
            Target = WindowsTarget.Windows11Only,
            MinBuild = 22621,
            Apply = ctx =>
            {
                const string sub = @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel";
                if (!ctx.Backup.BackupRegistryValue("gaming.global_timer_resolution", RegistryHive.LocalMachine, "64", sub, "GlobalTimerResolutionRequests"))
                    return new(false, "No se pudo guardar el respaldo de GlobalTimerResolutionRequests.");
                var written = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "GlobalTimerResolutionRequests", 1, RegistryValueKind.DWord);
                if (!written)
                {
                    ctx.Backup.RestoreRegistryForTweak("gaming.global_timer_resolution");
                    return new(false, "No se pudo activar GlobalTimerResolutionRequests.");
                }
                return new(true, "Resolución de temporizador global activada. Requiere reinicio.");
            },
            Revert = ctx =>
            {
                var restored = ctx.Backup.RestoreRegistryForTweak("gaming.global_timer_resolution");
                return new(restored, restored ? "Se recuperó la configuración anterior." : "No se pudo recuperar la configuración anterior.");
            },
            Detect = _ =>
            {
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64",
                    @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", out var v))
                    return null;
                return v is not null && Convert.ToInt32(v) == 1;
            }
        },
    };

    private static Tweak RegToggle(string id, string name, string desc, TweakCategory cat, RiskLevel risk, bool recommended, params (RegistryHive hive, string view, string subKey, string valueName, object onValue, RegistryValueKind kind, object? offValue)[] entries)
        => RegToggle(id, name, desc, cat, risk, recommended, WindowsTarget.Windows10And11, 0, entries);

    private static Tweak RegToggle(string id, string name, string desc, TweakCategory cat, RiskLevel risk, bool recommended, WindowsTarget target, params (RegistryHive hive, string view, string subKey, string valueName, object onValue, RegistryValueKind kind, object? offValue)[] entries)
        => RegToggle(id, name, desc, cat, risk, recommended, target, 0, entries);

    /// <summary>Ajuste de Windows 11 que solo aparece desde la build indicada.</summary>
    private static Tweak RegToggle(string id, string name, string desc, TweakCategory cat, RiskLevel risk, bool recommended, int minBuild, params (RegistryHive hive, string view, string subKey, string valueName, object onValue, RegistryValueKind kind, object? offValue)[] entries)
        => RegToggle(id, name, desc, cat, risk, recommended, WindowsTarget.Windows11Only, minBuild, entries);

    private static Tweak RegToggle(string id, string name, string desc, TweakCategory cat, RiskLevel risk, bool recommended, WindowsTarget target, int minBuild, params (RegistryHive hive, string view, string subKey, string valueName, object onValue, RegistryValueKind kind, object? offValue)[] entries)
    {
        return new Tweak
        {
            Id = id,
            Name = name,
            Description = desc,
            Category = cat,
            Risk = risk,
            Recommended = recommended,
            Target = target,
            MinBuild = minBuild,
            Reversible = true,
            RequiredRestoreEntries = entries.Length,
            Apply = ctx =>
            {
                foreach (var e in entries)
                {
                    if (!ctx.Backup.BackupRegistryValue(id, e.hive, e.view, e.subKey, e.valueName))
                        return new(false, "No se pudo guardar el respaldo. No se aplicaron cambios.");
                }

                foreach (var e in entries)
                {
                    var written = false;
                    if (e.valueName == "" && e.onValue is string value && value == "__DEFAULT__")
                    {
                        try
                        {
                            using var baseKey = RegistryKey.OpenBaseKey(e.hive, RegistryHelper.GetView(e.view));
                            using var key = baseKey.CreateSubKey(e.subKey, true);
                            if (key is not null)
                            {
                                key.SetValue("", "", RegistryValueKind.String);
                                written = true;
                            }
                        }
                        catch { }
                    }
                    else
                    {
                        written = RegistryHelper.SetValue(e.hive, e.view, e.subKey, e.valueName, e.onValue, e.kind);
                    }

                    if (!written)
                    {
                        var restored = ctx.Backup.RestoreRegistryForTweak(id);
                        return new(false, restored
                            ? "No se pudo escribir el ajuste. Se recuperó la configuración anterior."
                            : "No se pudo escribir el ajuste ni completar la restauración.");
                    }
                }

                return new(true, "Ajuste aplicado.");
            },
            Revert = ctx =>
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                return new(restored, restored
                    ? "Se recuperó la configuración anterior."
                    : "No se pudo recuperar la configuración anterior.");
            },
            Detect = ctx =>
            {
                try
                {
                    // Todo-o-nada: si una sola entrada no coincide, el ajuste no está aplicado.
                    foreach (var e in entries)
                    {
                        // classic context menu: the default InprocServer32 value must be empty
                        if (e.valueName == "" && e.onValue is string s && s == "__DEFAULT__")
                        {
                            using var baseKey = RegistryKey.OpenBaseKey(e.hive, RegistryHelper.GetView(e.view));
                            using var k = baseKey.OpenSubKey(e.subKey, false);
                            if (k is null || k.GetValue("", null) is not string defaultValue || defaultValue.Length != 0)
                                return false;
                            continue;
                        }

                        if (!RegistryHelper.TryGetValue(e.hive, e.view, e.subKey, e.valueName, out var val))
                            return null;
                        if (!ValueEquals(val, e.onValue, e.kind)) return false;
                    }
                    return true;
                }
                catch { return null; }
            }
        };
    }

    private static bool ValueEquals(object? actual, object expected, RegistryValueKind kind)
    {
        if (actual is null) return false;
        try
        {
            return kind switch
            {
                RegistryValueKind.DWord => Convert.ToInt32(actual) == Convert.ToInt32(expected),
                RegistryValueKind.QWord => Convert.ToInt64(actual) == Convert.ToInt64(expected),
                RegistryValueKind.String or RegistryValueKind.ExpandString => string.Equals(actual.ToString(), expected.ToString(), StringComparison.Ordinal),
                _ => string.Equals(actual.ToString(), expected.ToString(), StringComparison.OrdinalIgnoreCase)
            };
        }
        catch { return false; }
    }

}
