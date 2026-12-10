using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using GearShift.Models;
using GearShift.Services;

namespace GearShift.Tweaks;

public static class TweakCatalog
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

    private static Tweak HagsTweak() => new()
    {
        Id = "gaming.hags",
        Name = "Programación de GPU acelerada por hardware (HAGS)",
        Description = "Activa HAGS si el hardware/controlador lo soporta. Puede mejorar latencia en algunos sistemas; en otros no aporta cambios. Requiere reinicio.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        RequiresRestart = true,
        Apply = ctx =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
            if (!ctx.Backup.BackupRegistryValue("gaming.hags", RegistryHive.LocalMachine, "64", sub, "HwSchMode"))
                return new(false, "No se pudo guardar el respaldo de HAGS.");
            var written = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "HwSchMode", 2, RegistryValueKind.DWord);
            if (!written)
            {
                ctx.Backup.RestoreRegistryForTweak("gaming.hags");
                return new(false, "No se pudo activar HAGS.");
            }
            return new(true, "HAGS habilitado. Requiere reinicio.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("gaming.hags");
            return new(restored, restored ? "Se recuperó la configuración anterior." : "No se pudo recuperar la configuración anterior.");
        },
        Detect = ctx =>
        {
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64",
                @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", out var v))
                return null;
            return v is not null && Convert.ToInt32(v) == 2;
        }
    };

    /// <summary>
    /// Perfil "Personalizar" de Opciones de rendimiento: desactiva animaciones, sombras,
    /// Peek y miniaturas, y conserva los cuatro efectos que no cuestan legibilidad.
    /// </summary>
    private static Tweak VisualEffectsTweak() => new()
    {
        Id = VisualEffectsService.TweakId,
        Name = "Efectos visuales: rendimiento conservando 4 efectos",
        Description = "Desactiva animaciones, sombras, Peek y miniaturas, y mantiene solo cuadros combinados, contenido al arrastrar, selección translúcida y suavizado de fuentes. Guarda el perfil como Personalizar para que Windows no lo revierta al iniciar sesión.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        RequiredRestoreEntries = VisualEffectsService.BackedUpValueCount,
        Notes = "Equivale a Opciones de rendimiento > Efectos visuales > Personalizar con esas cuatro casillas marcadas. Comprobable en SystemPropertiesPerformance.exe.",
        Apply = ctx =>
        {
            var (ok, message) = VisualEffectsService.Apply(ctx.Backup);
            return new(ok, message);
        },
        Revert = ctx =>
        {
            if (!ctx.Backup.RestoreRegistryForTweak(VisualEffectsService.TweakId))
                return new(false, "No se pudo recuperar la configuración anterior de efectos visuales.");
            VisualEffectsService.ApplyToCurrentSession();
            return new(true, "Se recuperó la configuración anterior de efectos visuales.");
        },
        Detect = _ => VisualEffectsService.Detect()
    };

    private static Tweak DeliveryOptimizationTweak() => new()
    {
        Id = "privacy.delivery_optimization",
        Name = "Limitar Delivery Optimization (no subir actualizaciones a otros PCs)",
        Description = "Evita compartir actualizaciones descargadas con otros equipos por Internet (modo solo HTTP/0).",
        Category = TweakCategory.Privacidad,
        Risk = RiskLevel.Seguro,
        Recommended = true,
        Apply = ctx =>
        {
            const string sub = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
            if (!ctx.Backup.BackupRegistryValue("privacy.delivery_optimization", RegistryHive.LocalMachine, "64", sub, "DODownloadMode"))
                return new(false, "No se pudo guardar el respaldo de Delivery Optimization.");
            var written = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "DODownloadMode", 0, RegistryValueKind.DWord);
            if (!written)
            {
                ctx.Backup.RestoreRegistryForTweak("privacy.delivery_optimization");
                return new(false, "No se pudo cambiar Delivery Optimization.");
            }
            return new(true, "Delivery Optimization limitado (modo 0).");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("privacy.delivery_optimization");
            return new(restored, restored ? "Se recuperó la configuración anterior." : "No se pudo recuperar la configuración anterior.");
        },
        Detect = ctx =>
        {
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64",
                @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", out var v))
                return null;
            return v is not null && Convert.ToInt32(v) == 0;
        }
    };

    private static Tweak PowerPlanTweak() => new()
    {
        Id = "perf.power_plan_high",
        Name = "Activar plan de energía Alto rendimiento",
        Description = "Activa el plan de Alto rendimiento. Recomendado en equipos de escritorio; en portátiles puede reducir batería.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Notes = "No recomendado para portátiles con batería.",
        Apply = ctx =>
        {
            if (!ctx.Backup.BackupActivePowerPlan("perf.power_plan_high"))
                return new(false, "No se pudo guardar el plan de energía actual.");

            var result = ShellRunner.Run("powercfg", "/setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
            if (!result.ok) result = ShellRunner.Run("powercfg", "/setactive SCHEME_MAX");
            if (result.ok) return new(true, "Plan de alto rendimiento activado.");

            ctx.Backup.RestorePowerPlan("perf.power_plan_high");
            return new(false, "No se pudo cambiar el plan de energía: " + result.msg);
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestorePowerPlan("perf.power_plan_high");
            return new(restored, restored ? "Se recuperó el plan de energía anterior." : "No se pudo recuperar el plan de energía anterior.");
        },
        Detect = ctx =>
        {
            var r = ShellRunner.Run("powercfg", "/getactivescheme");
            if (!r.ok) return null;
            var o = r.stdout;
            return o.Contains("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase)
                || o.Contains("Alto rendimiento", StringComparison.OrdinalIgnoreCase)
                || o.Contains("High performance", StringComparison.OrdinalIgnoreCase);
        }
    };

    private static Tweak CleanupTempTweak() => new()
    {
        Id = "system.cleanup_temp",
        Name = "Limpiar archivos temporales del usuario y sistema",
        Description = "Elimina archivos temporales comunes (TEMP). No toca archivos personales. Operación puntual (no mantiene estado 'aplicado').",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Reversible = false,
        IsAction = true,
        Apply = ctx =>
        {
            int deleted = 0;
            var paths = new[] { Environment.GetEnvironmentVariable("TEMP"), @"C:\Windows\Temp" }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!).Distinct();
            foreach (var p in paths)
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.TopDirectoryOnly))
                        try { File.Delete(f); deleted++; } catch { }
                    foreach (var d in Directory.EnumerateDirectories(p, "*", SearchOption.TopDirectoryOnly))
                        try { Directory.Delete(d, true); deleted++; } catch { }
                }
                catch { }
            }
            return new(true, $"Limpieza completada. Elementos eliminados (aprox.): {deleted}.");
        },
        Detect = _ => null
    };

    private static Tweak RestorePointTweak() => new()
    {
        Id = "system.restore_point",
        Name = "Crear punto de restauración",
        Description = "Crea un punto de restauración del sistema antes de aplicar otros cambios. Muy recomendado. Acción puntual.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Seguro,
        Recommended = true,
        Reversible = false,
        IsAction = true,
        Apply = ctx =>
        {
            var (ok, msg) = RestorePointService.Create();
            return new(ok, msg);
        },
        Detect = _ => null
    };

    // Servicios que un equipo doméstico no necesita. 3 = Manual, 4 = Deshabilitado.
    // Los ausentes se omiten, así que la misma lista vale en Windows 10 y 11.
    private static readonly (string Name, int Start)[] NonEssentialServices =
    {
        ("DiagTrack", 4),          // Experiencias de usuario conectadas y telemetría
        ("dmwappushservice", 4),   // Enrutamiento de mensajes WAP
        ("WMPNetworkSvc", 4),      // Compartir biblioteca de Windows Media Player
        ("Fax", 4),                // Fax
        ("RetailDemo", 4),         // Modo demo de tienda
        ("wisvc", 4),              // Windows Insider
        ("MapsBroker", 4),         // Mapas descargados
        ("RemoteRegistry", 4),     // Registro remoto
        ("AJRouter", 4),           // AllJoyn (IoT)
        ("PNRPsvc", 4),            // Protocolo de nombres punto a punto
        ("p2psvc", 4),             // Agrupación punto a punto
        ("p2pimsvc", 4),           // Identidad punto a punto
        ("PNRPAutoReg", 4),        // Publicación automática PNRP
        ("PeerDistSvc", 4),        // BranchCache
        ("WinRM", 4),              // Administración remota de Windows
        ("SysMain", 3),            // Superfetch
        ("TrkWks", 3)              // Seguimiento de vínculos distribuidos
    };

    private const string ServiceRegistryRoot = @"SYSTEM\CurrentControlSet\Services\";

    private static Tweak ServicesTrimTweak() => new()
    {
        Id = "system.services_trim",
        Name = "Poner servicios no esenciales en Manual o Deshabilitado",
        Description = "Deshabilita telemetría, fax, demo de tienda, mapas descargados, registro remoto, AllJoyn, red punto a punto, BranchCache y WinRM; deja SysMain y el seguimiento de vínculos en Manual. No toca audio, red, seguridad, actualizaciones, RPC, Plug and Play ni el Programador de tareas.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "Solo procesa servicios presentes y guarda el tipo de inicio original de cada uno. Puede afectar Windows Insider, fax, mapas sin conexión, administración remota y diagnóstico de Microsoft. Los servicios deshabilitados se detienen; reinicia si algún cambio no surte efecto.",
        Apply = ctx =>
        {
            const string id = "system.services_trim";
            var present = NonEssentialServices
                .Where(service => RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", ServiceRegistryRoot + service.Name))
                .ToList();
            if (present.Count == 0)
                return new(false, "No se encontraron los servicios objetivo en este equipo.");

            foreach (var service in present)
            {
                if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64",
                    ServiceRegistryRoot + service.Name, "Start"))
                    return new(false, "No se pudo guardar el respaldo del servicio " + service.Name + ". No se hicieron cambios.");
            }

            var configured = ShellRunner.PowerShell(BuildServicesApplyScript(present), 120000);
            if (!configured.ok)
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                var synchronized = restored && ShellRunner.PowerShell(BuildServicesSyncScript(NonEssentialServices.Select(service => service.Name)), 120000).ok;
                return new(false, restored
                    ? synchronized
                        ? "No se pudieron ajustar los servicios. Se recuperó la configuración anterior: " + configured.msg
                        : "No se pudieron ajustar los servicios. Se recuperaron los valores de registro; reinicia para completar la restauración. " + configured.msg
                    : "No se pudieron ajustar los servicios ni completar la restauración: " + configured.msg);
            }

            var disabled = present.Count(service => service.Start == 4);
            return new(true, $"Servicios ajustados: {present.Count} ({disabled} deshabilitados, {present.Count - disabled} en manual). Reinicia si algún cambio no surte efecto.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("system.services_trim");
            if (!restored) return new(false, "No se encontró un respaldo válido de los servicios.");

            var synchronized = ShellRunner.PowerShell(BuildServicesSyncScript(NonEssentialServices.Select(service => service.Name)), 120000);
            return new(true, synchronized.ok
                ? "Se restauraron los tipos de inicio originales de los servicios."
                : "Se restauraron los valores de registro. Reinicia Windows para completar la restauración: " + synchronized.msg);
        },
        Detect = _ =>
        {
            var present = 0;
            var disabled = new List<string>();
            foreach (var service in NonEssentialServices)
            {
                var subKey = ServiceRegistryRoot + service.Name;
                if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", subKey))
                    continue;

                present++;
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", subKey, "Start", out var value))
                    return null;
                if (value is null || Convert.ToInt32(value) != service.Start)
                    return false;
                if (service.Start == 4) disabled.Add(service.Name);
            }

            if (present == 0) return null;
            if (disabled.Count == 0) return true;

            var status = ShellRunner.PowerShell(BuildServicesStatusScript(disabled));
            if (!status.ok || string.IsNullOrWhiteSpace(status.stdout)) return null;
            return bool.TryParse(status.stdout.Trim(), out var stopped) ? stopped : null;
        }
    };

    private static string BuildServicesApplyScript(IEnumerable<(string Name, int Start)> services)
    {
        var script = new StringBuilder();
        script.AppendLine("$specs = @(");
        foreach (var service in services)
        {
            var startup = service.Start == 4 ? "Disabled" : "Manual";
            script.AppendLine("    [pscustomobject]@{ Name = '" + service.Name + "'; StartupType = '" + startup + "' }");
        }
        script.AppendLine(")");
        script.AppendLine("foreach ($spec in $specs) { Set-Service -Name $spec.Name -StartupType $spec.StartupType -ErrorAction Stop }");
        script.AppendLine("foreach ($spec in $specs) {");
        script.AppendLine("    if ($spec.StartupType -eq 'Disabled') {");
        script.AppendLine("        $svc = Get-Service -Name $spec.Name -ErrorAction Stop");
        script.AppendLine("        if ($svc.Status -eq 'Running') { Stop-Service -Name $spec.Name -Force -ErrorAction Stop }");
        script.AppendLine("    }");
        script.AppendLine("}");
        script.AppendLine("$running = @()");
        script.AppendLine("foreach ($spec in $specs) {");
        script.AppendLine("    if ($spec.StartupType -eq 'Disabled') {");
        script.AppendLine("        $svc = Get-Service -Name $spec.Name -ErrorAction Stop");
        script.AppendLine("        if ($svc.Status -eq 'Running') { $running += $spec.Name }");
        script.AppendLine("    }");
        script.AppendLine("}");
        script.AppendLine("if ($running.Count -gt 0) { throw ('No se pudieron detener: ' + ($running -join ', ')) }");
        script.AppendLine("'Tipos de inicio aplicados.'");
        return script.ToString();
    }

    /// <summary>Comprueba que los servicios deshabilitados no sigan ejecutándose.</summary>
    private static string BuildServicesStatusScript(IEnumerable<string> names)
    {
        var script = """
            $names = @(__NAMES__)
            $running = @()
            foreach ($name in $names) {
                $svc = Get-Service -Name $name -ErrorAction Stop
                if ($svc.Status -eq 'Running') { $running += $name }
            }
            [bool]($running.Count -eq 0) | ConvertTo-Json -Compress
            """;
        return script.Replace("__NAMES__", string.Join(", ", names.Select(name => "'" + name + "'")));
    }

    /// <summary>Devuelve al Administrador de servicios el tipo de inicio que figura en el Registro.</summary>
    private static string BuildServicesSyncScript(IEnumerable<string> names)
    {
        const string template = """
            $names = @(__NAMES__)
            $errors = @()
            foreach ($name in $names) {
                $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$name"
                if (-not (Test-Path -LiteralPath $key)) { continue }
                $start = [int](Get-ItemProperty -LiteralPath $key -Name Start -ErrorAction Stop).Start
                $type = switch ($start) {
                    0 { 'Boot' }
                    1 { 'System' }
                    2 { 'Automatic' }
                    3 { 'Manual' }
                    4 { 'Disabled' }
                    default { $null }
                }
                if ($null -eq $type) { continue }
                try {
                    Set-Service -Name $name -StartupType $type -ErrorAction Stop
                    if ($type -eq 'Automatic') { Start-Service -Name $name -ErrorAction SilentlyContinue }
                } catch {
                    $errors += "${name}: $($_.Exception.Message)"
                }
            }
            if ($errors.Count -gt 0) { throw ($errors -join ' | ') }
            'Tipos de inicio sincronizados.'
            """;
        return template.Replace("__NAMES__",
            string.Join(", ", names.Select(name => "'" + name + "'")));
    }

    private static Tweak WindowedGameOptimizationsTweak() => new()
    {
        Id = "gaming.windowed_optimizations",
        Name = "Activar optimizaciones para juegos en ventana (Win11)",
        Description = "Activa el modelo de presentación flip para juegos DirectX 10/11 en ventana o ventana sin bordes, lo que reduce latencia y habilita VRR/Auto HDR en pantallas compatibles.",
        Category = TweakCategory.Gaming,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Target = WindowsTarget.Windows11Only,
        MinBuild = 22000,
        Notes = "Requiere reiniciar el juego. Auto HDR fuerza esta opción. Algunos juegos antiguos pueden comportarse peor; revierte el ajuste en ese caso.",
        Apply = ctx =>
        {
            const string id = "gaming.windowed_optimizations";
            const string sub = @"Software\Microsoft\DirectX\UserGpuPreferences";
            const string valueName = "DirectXUserGlobalSettings";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", sub, valueName))
                return new(false, "No se pudo guardar el respaldo de la configuración de DirectX.");

            var current = RegistryHelper.GetValue(RegistryHive.CurrentUser, "64", sub, valueName) as string;
            var updated = SetDirectXGlobalOption(current, "SwapEffectUpgradeEnable", "1");
            if (!RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", sub, valueName, updated, RegistryValueKind.String))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo escribir la configuración de DirectX.");
            }
            return new(true, "Optimizaciones para juegos en ventana activadas. Reinicia el juego.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("gaming.windowed_optimizations");
            return new(restored, restored
                ? "Se recuperó la configuración anterior de DirectX."
                : "No se pudo recuperar la configuración anterior de DirectX.");
        },
        Detect = _ =>
        {
            const string sub = @"Software\Microsoft\DirectX\UserGpuPreferences";
            if (!RegistryHelper.TryGetValue(RegistryHive.CurrentUser, "64", sub, "DirectXUserGlobalSettings", out var value))
                return null;
            if (value is not string text || string.IsNullOrWhiteSpace(text))
                return false;

            var option = text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault(part => part.StartsWith("SwapEffectUpgradeEnable=", StringComparison.OrdinalIgnoreCase));
            return option is not null && option.EndsWith("=1", StringComparison.Ordinal);
        }
    };

    private static string SetDirectXGlobalOption(string? current, string key, string value)
    {
        var parts = (current ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !part.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            .ToList();
        parts.Add(key + "=" + value);
        return string.Join(";", parts) + ";";
    }

    private static Tweak MemoryIntegrityTweak() => new()
    {
        Id = "perf.memory_integrity_off",
        Name = "Desactivar integridad de memoria (HVCI)",
        Description = "Desactiva la integridad de memoria (HVCI/Core Isolation). Puede recuperar rendimiento en juegos y aplicaciones que usan virtualización, pero reduce la protección frente a controladores maliciosos.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Notes = "Solo para equipos de pruebas o gaming donde la ganancia compense el riesgo. Requiere reinicio. Puede afectar a Hyper-V, WSL2, máquinas virtuales y controladores. Si la directiva está bloqueada por UEFI o administración, el cambio no se aplicará.",
        Apply = ctx =>
        {
            const string id = "perf.memory_integrity_off";
            const string sub = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "Enabled"))
                return new(false, "No se pudo guardar el respaldo de integridad de memoria.");

            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "Enabled", 0, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo desactivar integridad de memoria. Puede estar bloqueada por directiva o UEFI.");
            }
            return new(true, "Integridad de memoria desactivada. Reinicia Windows para aplicarlo.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.memory_integrity_off");
            return new(restored, restored
                ? "Se restauró el estado anterior. Reinicia Windows."
                : "No se pudo restaurar el estado anterior.");
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "Enabled", out var value))
                return null;
            return value is not null && Convert.ToInt32(value) == 0;
        }
    };

    private static Tweak FastStartupTweak() => new()
    {
        Id = "system.fast_startup_off",
        Name = "Desactivar inicio rápido (Fast Startup)",
        Description = "Fuerza un apagado completo en lugar del inicio híbrido. Puede evitar problemas de controladores, doble arranque y estados inconsistentes; el arranque puede tardar algo más.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        RequiresRestart = true,
        Reversible = true,
        Notes = "No borra archivos ni desactiva la hibernación. Windows puede tardar unos segundos más en arrancar, pero el apagado es completo.",
        Apply = ctx =>
        {
            const string id = "system.fast_startup_off";
            const string sub = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", sub, "HiberbootEnabled"))
                return new(false, "No se pudo guardar el respaldo de inicio rápido.");
            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "HiberbootEnabled", 0, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo desactivar el inicio rápido.");
            }
            return new(true, "Inicio rápido desactivado. Se aplicará en el próximo apagado.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("system.fast_startup_off");
            return new(restored, restored
                ? "Se restauró el inicio rápido anterior."
                : "No se pudo restaurar el inicio rápido anterior.");
        },
        Detect = _ =>
        {
            const string sub = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "HiberbootEnabled", out var value))
                return null;
            return value is not null && Convert.ToInt32(value) == 0;
        }
    };

    private static Tweak TelemetryTasksTweak() => new()
    {
        Id = "system.telemetry_tasks",
        Name = "Deshabilitar tareas de telemetría y compatibilidad",
        Description = "Desactiva tareas programadas de telemetría, compatibilidad, feedback y errores que consumen CPU y disco en segundo plano. No toca Windows Update ni el mantenimiento esencial.",
        Category = TweakCategory.Sistema,
        Risk = RiskLevel.Seguro,
        Recommended = false,
        Reversible = true,
        Notes = "Guarda el estado original de cada tarea y las vuelve a habilitar al revertir. Microsoft puede recrear algunas tareas tras una actualización de Windows.",
        HasCustomRestoreData = () => ScheduledTaskService.HasRestoreData,
        Apply = _ =>
        {
            var result = ScheduledTaskService.Apply();
            return new(result.Success, result.Message);
        },
        Revert = _ =>
        {
            var result = ScheduledTaskService.Restore();
            return new(result.Success, result.Message);
        },
        Detect = _ => ScheduledTaskService.DetectApplied()
    };

    private static Tweak SearchIndexingTweak() => new()
    {
        Id = "perf.search_indexing_pause",
        Name = "Pausar la indexación de Windows Search",
        Description = "Detiene el servicio de indexación y lo deja en Manual para reducir actividad de CPU y disco. La búsqueda del menú Inicio puede tardar más o no encontrar archivos hasta que lo reactives.",
        Category = TweakCategory.Rendimiento,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        Reversible = true,
        Notes = "No desinstala ni borra el índice. Al revertir se restaura el tipo de inicio y se vuelve a iniciar el servicio si era automático. Útil en equipos con discos lentos o mucha actividad de E/S.",
        Apply = ctx =>
        {
            const string id = "perf.search_indexing_pause";
            var subKey = ServiceRegistryRoot + "WSearch";
            if (!RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64", subKey))
                return new(false, "El servicio Windows Search no está instalado en este equipo.");
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", subKey, "Start"))
                return new(false, "No se pudo guardar el respaldo de Windows Search.");

            var configured = ShellRunner.PowerShell(BuildServicesApplyScript(new[] { ("WSearch", 3) }), 60000);
            if (!configured.ok)
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, restored
                    ? "No se pudo pausar la indexación. Se recuperó la configuración anterior: " + configured.msg
                    : "No se pudo pausar la indexación ni restaurar el estado anterior: " + configured.msg);
            }

            var stopped = ShellRunner.PowerShell("""
                $svc = Get-Service -Name WSearch -ErrorAction Stop
                if ($svc.Status -eq 'Running') { Stop-Service -Name WSearch -Force -ErrorAction Stop }
                $svc = Get-Service -Name WSearch -ErrorAction Stop
                if ($svc.Status -eq 'Running') { throw 'Windows Search sigue en ejecución.' }
                'Indexación detenida.'
                """, 60000);
            if (!stopped.ok)
            {
                var restored = ctx.Backup.RestoreRegistryForTweak(id);
                var synchronized = restored && ShellRunner.PowerShell(BuildServicesSyncScript(new[] { "WSearch" }), 60000).ok;
                return new(false, restored
                    ? synchronized
                        ? "No se pudo detener la indexación. Se recuperó la configuración anterior: " + stopped.msg
                        : "No se pudo detener la indexación. Se restauró el registro; reinicia para completar la restauración: " + stopped.msg
                    : "No se pudo detener la indexación ni restaurar el estado anterior: " + stopped.msg);
            }

            return new(true, "Indexación detenida y servicio en Manual.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("perf.search_indexing_pause");
            if (!restored) return new(false, "No se encontró un respaldo válido de Windows Search.");

            var synchronized = ShellRunner.PowerShell(BuildServicesSyncScript(new[] { "WSearch" }), 60000);
            return new(true, synchronized.ok
                ? "Servicio de indexación restaurado."
                : "Se restauró el registro; reinicia para completar la restauración: " + synchronized.msg);
        },
        Detect = _ =>
        {
            if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", ServiceRegistryRoot + "WSearch", "Start", out var value))
                return null;
            if (value is null || Convert.ToInt32(value) != 3) return false;

            var status = ShellRunner.PowerShell("""
                $svc = Get-Service -Name WSearch -ErrorAction SilentlyContinue
                if ($null -eq $svc) { 'missing' }
                elseif ($svc.Status -eq 'Running') { 'running' }
                else { 'stopped' }
                """);
            if (!status.ok || string.IsNullOrWhiteSpace(status.stdout)) return null;
            return status.stdout.Trim() switch
            {
                "stopped" => true,
                "running" => false,
                _ => null
            };
        }
    };

    private static IEnumerable<string> GetTcpInterfaceSubKeys()
    {
        var list = new List<string>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", false);
            if (key is null) return list;
            foreach (var name in key.GetSubKeyNames())
                list.Add(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\" + name);
        }
        catch { }
        return list;
    }

    private static Tweak TcpAckTweak() => new()
    {
        Id = "net.tcp_ack_nodelay",
        Name = "TCP: desactivar Nagle y ACK retardado",
        Description = "Aplica TCPNoDelay=1 y TcpAckFrequency=1 a las interfaces TCP/IP. Solo afecta tráfico TCP, no juegos que usan UDP; puede aumentar paquetes ACK y no garantiza menor ping. Reversible.",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Notes = "Afecta a todas las interfaces de red del sistema.",
        Apply = ctx =>
        {
            var subs = GetTcpInterfaceSubKeys().ToList();
            if (subs.Count == 0) return new(false, "No se encontraron interfaces TCP/IP.");

            foreach (var sub in subs)
            {
                if (!ctx.Backup.BackupRegistryValue("net.tcp_ack_nodelay", RegistryHive.LocalMachine, "64", sub, "TcpAckFrequency")
                    || !ctx.Backup.BackupRegistryValue("net.tcp_ack_nodelay", RegistryHive.LocalMachine, "64", sub, "TCPNoDelay"))
                    return new(false, "No se pudo guardar el respaldo de la configuración TCP.");
            }

            foreach (var sub in subs)
            {
                var ackWritten = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "TcpAckFrequency", 1, RegistryValueKind.DWord);
                var noDelayWritten = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", sub, "TCPNoDelay", 1, RegistryValueKind.DWord);
                if (!ackWritten || !noDelayWritten)
                {
                    var restored = ctx.Backup.RestoreRegistryForTweak("net.tcp_ack_nodelay");
                    return new(false, restored
                        ? "No se pudo cambiar la configuración TCP. Se recuperaron los valores anteriores."
                        : "No se pudo cambiar la configuración TCP ni completar la restauración.");
                }
            }

            return new(true, $"TCP sin Nagle aplicado a {subs.Count} interfaces.");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("net.tcp_ack_nodelay");
            return new(restored, restored ? "Se recuperó la configuración TCP anterior." : "No se pudo recuperar la configuración TCP anterior.");
        },
        Detect = ctx =>
        {
            var subs = GetTcpInterfaceSubKeys().ToList();
            if (subs.Count == 0) return null;
            foreach (var sub in subs)
            {
                if (!RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "TcpAckFrequency", out var ack)
                    || !RegistryHelper.TryGetValue(RegistryHive.LocalMachine, "64", sub, "TCPNoDelay", out var nodelay))
                    return null;
                if (ack is null || nodelay is null) return false;
                if (Convert.ToInt32(ack) != 1 || Convert.ToInt32(nodelay) != 1) return false;
            }
            return true;
        }
    };

    private static Tweak NicLowLatencyTweak() => new()
    {
        Id = "net.nic_low_latency",
        Name = "Adaptador de red: modo baja latencia (avanzado)",
        Description = "Desactiva propiedades compatibles de Interrupt Moderation, Energy-Efficient Ethernet, Flow Control y ahorro de energía en adaptadores físicos activos. Depende del driver y puede afectar latencia o rendimiento.",
        Category = TweakCategory.Red,
        Risk = RiskLevel.Avanzado,
        Recommended = false,
        Reversible = true,
        Notes = "Guarda los valores originales por adaptador y propiedad. Puede requerir reiniciar el adaptador o Windows para surtir efecto; solo cambia propiedades compatibles con el controlador y no se usa en perfiles.",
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

    /// <summary>
    /// Retira los paquetes reales de Widgets (Web Experience Pack y Widgets Platform Runtime)
    /// y bloquea el panel/botón con directivas. La detección exige las dos cosas a la vez.
    /// </summary>
    private static Tweak WidgetsRemovalTweak() => new()
    {
        Id = "debloat.widgets",
        Name = "Eliminar Widgets y Panel de noticias (Win11)",
        Description = "Desinstala Windows Web Experience Pack y Widgets Platform Runtime, elimina sus copias provisionadas y bloquea el panel con directivas. No es una simple ocultación del botón.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = false,
        Target = WindowsTarget.Windows11Only,
        MinBuild = 22000,
        Notes = "Los paquetes se eliminan para todos los usuarios y no se restauran automáticamente. Windows Update o Microsoft Store podrían reinstalar componentes; las directivas mantienen el panel bloqueado. Puede afectar al panel de Widgets y a superficies web del shell que compartan el paquete.",
        Apply = ctx =>
        {
            const string id = "debloat.widgets";
            const string dsh = @"SOFTWARE\Policies\Microsoft\Dsh";
            const string advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", advanced, "TaskbarDa")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", dsh, "AllowNewsAndInterests")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", dsh, "DisableWidgetsBoard"))
                return new(false, "No se pudo guardar el respaldo de las directivas de Widgets. No se hicieron cambios.");

            const string removeScript = """
                $ErrorActionPreference = 'Stop'
                Get-Process -Name 'WidgetService', 'Widgets', 'WindowsWidgets' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                $names = @('MicrosoftWindows.Client.WebExperience', 'Microsoft.WidgetsPlatformRuntime')
                $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })

                foreach ($package in $current) {
                    Remove-AppxPackage -Package $package.PackageFullName -AllUsers -ErrorAction Stop
                }
                foreach ($package in $provisioned) {
                    Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName -AllUsers -ErrorAction Stop | Out-Null
                }

                $remaining = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $remainingProvisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })
                if ($remaining.Count -gt 0 -or $remainingProvisioned.Count -gt 0) {
                    throw 'Los paquetes de Widgets siguen presentes después de la eliminación.'
                }

                Get-Process -Name 'WidgetService', 'Widgets', 'WindowsWidgets' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                'Paquetes de Widgets retirados para todos los usuarios.'
                """;
            var removed = ShellRunner.PowerShell(removeScript, 120000);
            if (!removed.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudieron retirar los paquetes de Widgets. Se restauraron las directivas: " + removed.msg);
            }

            var taskbarSet = RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", advanced,
                "TaskbarDa", 0, RegistryValueKind.DWord);
            var allowSet = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", dsh,
                "AllowNewsAndInterests", 0, RegistryValueKind.DWord);
            var boardSet = RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", dsh,
                "DisableWidgetsBoard", 1, RegistryValueKind.DWord);
            if (!taskbarSet || !allowSet || !boardSet)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "Los paquetes se retiraron, pero no se pudieron escribir todas las directivas. Se restauró el estado anterior de las directivas; vuelve a aplicar para completar el bloqueo.");
            }

            var verified = DetectWidgetsRemoval();
            if (verified != true)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, verified.HasValue
                    ? "Windows no confirmó la eliminación completa de Widgets. Se restauraron las directivas; revisa el estado y vuelve a intentarlo."
                    : "Se retiraron los paquetes, pero no se pudo verificar el estado completo. Ejecuta como administrador y vuelve a comprobar.");
            }

            return new(true, "Widgets eliminado: paquetes Web Experience y Widgets Platform Runtime retirados para todos los usuarios; panel y botón bloqueados por directiva. Reinicia Explorer o Windows.");
        },
        Detect = _ => DetectWidgetsRemoval()
    };

    /// <summary>Estado conjunto: paquetes instalados/provisionados ausentes y las tres directivas aplicadas.</summary>
    private static bool? DetectWidgetsRemoval()
    {
        const string script = """
            $ErrorActionPreference = 'Stop'
            $names = @('MicrosoftWindows.Client.WebExperience', 'Microsoft.WidgetsPlatformRuntime')
            $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
            $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })

            $dsh = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' -ErrorAction SilentlyContinue
            $policyOk = $null -ne $dsh `
                -and $null -ne $dsh.PSObject.Properties['AllowNewsAndInterests'] `
                -and [int]$dsh.AllowNewsAndInterests -eq 0 `
                -and $null -ne $dsh.PSObject.Properties['DisableWidgetsBoard'] `
                -and [int]$dsh.DisableWidgetsBoard -eq 1

            $taskbar = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name TaskbarDa -ErrorAction SilentlyContinue
            $taskbarOk = $null -ne $taskbar `
                -and $null -ne $taskbar.PSObject.Properties['TaskbarDa'] `
                -and [int]$taskbar.TaskbarDa -eq 0

            [bool]($current.Count -eq 0 -and $provisioned.Count -eq 0 -and $policyOk -and $taskbarOk) | ConvertTo-Json -Compress
            """;
        return ReadPowerShellBoolean(script);
    }

    private static Tweak XboxAppsTweak() => new()
    {
        Id = "debloat.xbox_ecosystem",
        Name = "Desinstalar aplicaciones Xbox y Gaming Services",
        Description = "Retira Xbox App, Game Bar, Identity Provider, componentes Xbox AppX y Gaming Services; elimina las entradas de servicio GamingServices y GamingServicesNet.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = false,
        Notes = "Afecta Xbox app, Game Pass, instalaciones de juegos de Microsoft Store, Game Bar y funciones Xbox Live. Windows o Microsoft Store podrían reinstalar componentes. No elimina controladores comunes de Windows.",
        Apply = _ =>
        {
            const string script = """
                $names = @(
                    'Microsoft.GamingApp',
                    'Microsoft.GamingServices',
                    'Microsoft.XboxIdentityProvider',
                    'Microsoft.Xbox.TCUI',
                    'Microsoft.XboxSpeechToTextOverlay',
                    'Microsoft.XboxGamingOverlay',
                    'Microsoft.XboxApp',
                    'Microsoft.XboxGameOverlay'
                )
                foreach ($service in @('GamingServices', 'GamingServicesNet')) {
                    Stop-Service -Name $service -Force -ErrorAction SilentlyContinue
                }
                $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop)
                $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop)
                foreach ($name in $names) {
                    foreach ($package in @($current | Where-Object { $_.Name -eq $name })) {
                        Remove-AppxPackage -Package $package.PackageFullName -AllUsers -ErrorAction Stop
                    }
                    foreach ($package in @($provisioned | Where-Object { $_.DisplayName -eq $name })) {
                        Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName -AllUsers -ErrorAction Stop | Out-Null
                    }
                }
                foreach ($service in @('GamingServices', 'GamingServicesNet')) {
                    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$service"
                    if (Test-Path -LiteralPath $key) {
                        Remove-Item -LiteralPath $key -Recurse -Force -ErrorAction Stop
                    }
                }
                $remaining = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $remainingProvisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })
                $serviceKeys = @('GamingServices', 'GamingServicesNet') | Where-Object {
                    Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$_"
                }
                if ($remaining.Count -gt 0 -or $remainingProvisioned.Count -gt 0 -or $serviceKeys.Count -gt 0) {
                    throw 'Quedaron paquetes Xbox o servicios Gaming Services instalados.'
                }
                'Aplicaciones Xbox y Gaming Services retirados. Reinicia Windows para completar la limpieza.'
                """;
            var result = ShellRunner.PowerShell(script, 120000);
            return new(result.ok, result.ok ? result.stdout.Trim() : result.msg);
        },
        Detect = _ =>
        {
            const string script = """
                $names = @(
                    'Microsoft.GamingApp', 'Microsoft.GamingServices', 'Microsoft.XboxIdentityProvider',
                    'Microsoft.Xbox.TCUI', 'Microsoft.XboxSpeechToTextOverlay', 'Microsoft.XboxGamingOverlay',
                    'Microsoft.XboxApp', 'Microsoft.XboxGameOverlay'
                )
                $current = @(Get-AppxPackage -AllUsers -ErrorAction Stop | Where-Object { $names -contains $_.Name })
                $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object { $names -contains $_.DisplayName })
                $services = @('GamingServices', 'GamingServicesNet') | Where-Object {
                    Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$_"
                }
                [bool]($current.Count -eq 0 -and $provisioned.Count -eq 0 -and $services.Count -eq 0) | ConvertTo-Json -Compress
                """;
            return ReadPowerShellBoolean(script);
        }
    };

    private static Tweak XboxServicesTweak() => new()
    {
        Id = "debloat.xbox_live_services",
        Name = "Desactivar servicios Xbox Live y accesorios",
        Description = "Detiene y deshabilita autenticación Xbox Live, guardado en la nube, red Xbox y administración de accesorios.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = true,
        Notes = "Desactiva XblAuthManager, XblGameSave, XboxNetApiSvc y XboxGipSvc. Puede afectar partidas sincronizadas, funciones online y accesorios Xbox. Se conservan sus entradas de servicio para permitir restaurarlas.",
        Apply = ctx =>
        {
            const string id = "debloat.xbox_live_services";
            var services = new[] { "XblAuthManager", "XblGameSave", "XboxNetApiSvc", "XboxGipSvc" };
            var existing = services.Where(service =>
                RegistryHelper.KeyExists(RegistryHive.LocalMachine, "64",
                    @"SYSTEM\CurrentControlSet\Services\" + service)).ToList();
            if (existing.Count == 0)
                return new(false, "No se encontraron servicios Xbox instalados en este equipo.");

            foreach (var service in existing)
            {
                if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64",
                    @"SYSTEM\CurrentControlSet\Services\" + service, "Start"))
                    return new(false, "No se pudo guardar el respaldo del servicio " + service + ".");
            }

            foreach (var service in existing)
            {
                if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64",
                    @"SYSTEM\CurrentControlSet\Services\" + service, "Start", 4, RegistryValueKind.DWord))
                {
                    ctx.Backup.RestoreRegistryForTweak(id);
                    return new(false, "No se pudo deshabilitar " + service + "; se intentó restaurar la configuración anterior.");
                }
            }

            const string stopScript = """
                $names = @('XblAuthManager', 'XblGameSave', 'XboxNetApiSvc', 'XboxGipSvc')
                foreach ($name in $names) {
                    $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
                    if ($null -ne $svc -and $svc.Status -eq 'Running') {
                        Stop-Service -Name $name -Force -ErrorAction Stop
                    }
                }
                $running = @()
                foreach ($name in $names) {
                    $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
                    if ($null -ne $svc -and $svc.Status -eq 'Running') { $running += $name }
                }
                if ($running.Count -gt 0) { throw ('No se pudieron detener: ' + ($running -join ', ')) }
                'Servicios Xbox detenidos cuando estaban activos.'
                """;
            var stopped = ShellRunner.PowerShell(stopScript);
            if (!stopped.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudieron detener todos los servicios Xbox: " + stopped.msg);
            }

            return new(true, "Servicios Xbox deshabilitados: " + string.Join(", ", existing) + ".");
        },
        Revert = ctx =>
        {
            var restored = ctx.Backup.RestoreRegistryForTweak("debloat.xbox_live_services");
            return new(restored, restored
                ? "Se restauraron los tipos de inicio originales. Reinicia Windows o inicia manualmente los servicios que necesites."
                : "No se encontró un respaldo válido de los servicios Xbox.");
        },
        Detect = _ =>
        {
            const string script = """
                $services = @('XblAuthManager', 'XblGameSave', 'XboxNetApiSvc', 'XboxGipSvc')
                $present = @($services | Where-Object {
                    Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$_"
                })
                if ($present.Count -eq 0) { return }
                $enabled = @()
                $running = @()
                foreach ($service in $present) {
                    $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$service"
                    $start = (Get-ItemProperty -LiteralPath $key -Name Start -ErrorAction Stop).Start
                    if ([int]$start -ne 4) { $enabled += $service; continue }
                    $svc = Get-Service -Name $service -ErrorAction Stop
                    if ($svc.Status -eq 'Running') { $running += $service }
                }
                [bool]($enabled.Count -eq 0 -and $running.Count -eq 0) | ConvertTo-Json -Compress
                """;
            return ReadPowerShellBoolean(script);
        }
    };

    private static Tweak OneDriveRemovalTweak() => new()
    {
        Id = "debloat.onedrive",
        Name = "Desinstalar OneDrive y quitar inicio automático",
        Description = "Desinstala el cliente, detiene sus procesos, retira su tarea de actualización, quita su inicio automático y acceso del Explorador, y bloquea la sincronización automática.",
        Category = TweakCategory.Debloat,
        Risk = RiskLevel.Moderado,
        Recommended = false,
        Reversible = false,
        Notes = "No borra la carpeta personal OneDrive ni archivos sincronizados. Los datos siguen disponibles en OneDrive.com. El controlador Cloud Files de Windows se conserva porque lo utilizan otras aplicaciones.",
        Apply = ctx =>
        {
            const string id = "debloat.onedrive";
            const string policyPath = @"SOFTWARE\Policies\Microsoft\Windows\OneDrive";
            const string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
            const string shellPath = @"Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}";
            if (!ctx.Backup.BackupRegistryValue(id, RegistryHive.LocalMachine, "64", policyPath, "DisableFileSyncNGSC")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", runPath, "OneDrive")
                || !ctx.Backup.BackupRegistryValue(id, RegistryHive.CurrentUser, "64", shellPath, "System.IsPinnedToNameSpaceTree"))
                return new(false, "No se pudo guardar el respaldo de la configuración de OneDrive. No se hicieron cambios.");

            if (!RegistryHelper.SetValue(RegistryHive.LocalMachine, "64", policyPath,
                "DisableFileSyncNGSC", 1, RegistryValueKind.DWord))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo establecer la directiva para bloquear la sincronización de OneDrive.");
            }
            if (!RegistryHelper.SetValue(RegistryHive.CurrentUser, "64", shellPath,
                "System.IsPinnedToNameSpaceTree", 0, RegistryValueKind.DWord)
                || (RegistryHelper.Exists(RegistryHive.CurrentUser, "64", runPath, "OneDrive")
                    && !RegistryHelper.DeleteValue(RegistryHive.CurrentUser, "64", runPath, "OneDrive")))
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, "No se pudo quitar el inicio automático o la integración de OneDrive en el Explorador.");
            }

            const string script = """
                $ErrorActionPreference = 'Stop'
                Get-Process -Name OneDrive -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

                $candidates = @(
                    "$env:windir\SysWOW64\OneDriveSetup.exe",
                    "$env:windir\System32\OneDriveSetup.exe",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive\Update\OneDriveSetup.exe"
                )
                $appRoot = Join-Path $env:LOCALAPPDATA 'Microsoft\OneDrive'
                if (Test-Path -LiteralPath $appRoot) {
                    $candidates += @(Get-ChildItem -LiteralPath $appRoot -Filter 'OneDriveSetup.exe' -File -Recurse -ErrorAction SilentlyContinue |
                        Select-Object -ExpandProperty FullName)
                }
                $installer = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Unique | Select-Object -First 1
                if ($installer) {
                    $process = Start-Process -FilePath $installer -ArgumentList '/uninstall' -Wait -PassThru -WindowStyle Hidden
                    if ($process.ExitCode -ne 0) { throw "El desinstalador de OneDrive terminó con código $($process.ExitCode)." }
                } else {
                    $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
                    if ($winget) {
                        & $winget.Source uninstall --id Microsoft.OneDrive --exact --silent --accept-source-agreements --disable-interactivity
                        if ($LASTEXITCODE -ne 0) { throw "winget no pudo desinstalar OneDrive (código $LASTEXITCODE)." }
                    }
                }

                Get-Process -Name OneDrive -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                Get-ScheduledTask -ErrorAction SilentlyContinue |
                    Where-Object { $_.TaskName -like 'OneDrive Standalone Update Task*' } |
                    Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue | Out-Null

                $appRoots = @(
                    "$env:ProgramFiles\Microsoft OneDrive",
                    "${env:ProgramFiles(x86)}\Microsoft OneDrive",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive",
                    "$env:ProgramData\Microsoft OneDrive"
                )
                foreach ($root in $appRoots) {
                    if (Test-Path -LiteralPath $root) {
                        Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction Stop
                    }
                }
                @(
                    "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk",
                    "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\OneDrive.lnk"
                ) | ForEach-Object {
                    if (Test-Path -LiteralPath $_) { Remove-Item -LiteralPath $_ -Force -ErrorAction SilentlyContinue }
                }

                $uninstallPaths = @(
                    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
                )
                $remaining = @()
                foreach ($path in $uninstallPaths) {
                    $remaining += @(Get-ItemProperty -Path $path -ErrorAction SilentlyContinue |
                        Where-Object { $_.DisplayName -match '^Microsoft OneDrive' })
                }
                $running = @(Get-Process -Name OneDrive -ErrorAction SilentlyContinue)
                $exePaths = @(
                    "$env:ProgramFiles\Microsoft OneDrive\OneDrive.exe",
                    "${env:ProgramFiles(x86)}\Microsoft OneDrive\OneDrive.exe",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive\OneDrive.exe"
                )
                $leftoverExe = @($exePaths | Where-Object { Test-Path -LiteralPath $_ })
                if ($remaining.Count -gt 0 -or $running.Count -gt 0 -or $leftoverExe.Count -gt 0) {
                    throw 'OneDrive sigue registrado, instalado o ejecutándose. La directiva de bloqueo quedó aplicada.'
                }
                'Cliente OneDrive desinstalado; tarea de actualización retirada y sincronización bloqueada.'
                """;

            var result = ShellRunner.PowerShell(script, 120000);
            if (!result.ok)
            {
                ctx.Backup.RestoreRegistryForTweak(id);
                return new(false, result.msg);
            }
            return new(true, result.stdout.Trim());
        },
        Detect = _ =>
        {
            const string script = """
                $ErrorActionPreference = 'Stop'
                $uninstallPaths = @(
                    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
                    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
                )
                $installed = @()
                foreach ($path in $uninstallPaths) {
                    $installed += @(Get-ItemProperty -Path $path -ErrorAction SilentlyContinue |
                        Where-Object { $_.DisplayName -match '^Microsoft OneDrive' })
                }
                $running = @(Get-Process -Name OneDrive -ErrorAction SilentlyContinue)
                $exePaths = @(
                    "$env:ProgramFiles\Microsoft OneDrive\OneDrive.exe",
                    "${env:ProgramFiles(x86)}\Microsoft OneDrive\OneDrive.exe",
                    "$env:LOCALAPPDATA\Microsoft\OneDrive\OneDrive.exe"
                )
                $leftoverExe = @($exePaths | Where-Object { Test-Path -LiteralPath $_ })

                $policy = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\OneDrive' -Name DisableFileSyncNGSC -ErrorAction SilentlyContinue
                $policyOk = $null -ne $policy -and [int]$policy.DisableFileSyncNGSC -eq 1

                $run = Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name OneDrive -ErrorAction SilentlyContinue
                $runOk = $null -eq $run -or $null -eq $run.OneDrive

                $shell = Get-ItemProperty -Path 'HKCU:\Software\Classes\CLSID\{018D5C66-4533-4307-9B53-224DE2ED1FE6}' -Name 'System.IsPinnedToNameSpaceTree' -ErrorAction SilentlyContinue
                $shellValue = if ($null -eq $shell) { $null } else { $shell.'System.IsPinnedToNameSpaceTree' }
                $shellOk = $null -eq $shellValue -or [int]$shellValue -eq 0

                $updateTasks = @(Get-ScheduledTask -ErrorAction Stop | Where-Object { $_.TaskName -like 'OneDrive Standalone Update Task*' })
                $taskOk = $updateTasks.Count -eq 0

                [bool]($installed.Count -eq 0 -and $running.Count -eq 0 -and $leftoverExe.Count -eq 0 -and $policyOk -and $runOk -and $shellOk -and $taskOk) | ConvertTo-Json -Compress
                """;
            return ReadPowerShellBoolean(script);
        }
    };

    private static bool? ReadPowerShellBoolean(string script)
    {
        var result = ShellRunner.PowerShell(script);
        if (!result.ok || string.IsNullOrWhiteSpace(result.stdout)) return null;
        return bool.TryParse(result.stdout.Trim(), out var value) ? value : null;
    }

    private static Tweak RemoveAppxTweak(string id, string name, string desc, string packageName,
        RiskLevel risk = RiskLevel.Seguro, int minBuild = 0)
    {
        return new Tweak
        {
            Id = id,
            Name = name,
            Description = desc,
            Category = TweakCategory.Debloat,
            Risk = risk,
            Recommended = false,
            Reversible = false,
            MinBuild = minBuild,
            Notes = "No se restaura automáticamente. Reinstala la app desde Microsoft Store si la necesitas.",
            Apply = ctx =>
            {
                var script = $@"
                    $name = '{packageName}'
                    $installed = @(Get-AppxPackage -Name $name -AllUsers -ErrorAction Stop)
                    $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object {{ $_.DisplayName -eq $name }})

                    foreach ($packageName in @($installed | Select-Object -ExpandProperty PackageFullName -Unique)) {{
                        Remove-AppxPackage -Package $packageName -AllUsers -ErrorAction Stop
                    }}
                    foreach ($package in $provisioned) {{
                        Remove-AppxProvisionedPackage -Online -PackageName $package.PackageName -AllUsers -ErrorAction Stop | Out-Null
                    }}

                    $remaining = @(Get-AppxPackage -Name $name -AllUsers -ErrorAction Stop)
                    $remainingProvisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction Stop | Where-Object {{ $_.DisplayName -eq $name }})
                    if ($remaining.Count -gt 0 -or $remainingProvisioned.Count -gt 0) {{
                        throw 'El paquete sigue presente después de la eliminación.'
                    }}
                    if ($installed.Count -eq 0 -and $provisioned.Count -eq 0) {{
                        Write-Output 'El paquete ya estaba ausente.'
                    }} else {{
                        Write-Output 'Paquete eliminado para los usuarios actuales y los nuevos perfiles.'
                    }}";
                var result = ShellRunner.PowerShell(script);
                return new(result.ok, result.ok ? result.stdout.Trim() : result.msg);
            },
            Detect = ctx =>
            {
                var present = ctx.Appx?.IsPresent(packageName);
                return present.HasValue ? !present.Value : null;
            }
        };
    }

}
