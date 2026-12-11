# GearShift 1.1.0

Optimizador para Windows 11 (con soporte básico en Windows 10) hecho en WPF y .NET 11. Incluye ajustes de rendimiento y baja latencia, limpieza, liberación de RAM, control de procesos/arranque y afinado de GPU NVIDIA sin depender de runtimes externos.

## Versiones

- **Portátil**: descomprime el ZIP, deja `GearShift.exe` junto a sus DLL y ábrelo como administrador. Guarda su configuración en la misma carpeta y no instala motor ni tareas en segundo plano.
- **Instalador**: instala en `Program Files\GearShift` (configuración en `%AppData%\GearShift` y respaldos en `%ProgramData%\GearShift`). Permite activar el motor en segundo plano y el arranque automático. Al desinstalar puedes elegir **Full Remove** (revierte los cambios con respaldo y borra todo) o **Keep tweaks** (quita la app y deja tus ajustes aplicados).

## Qué incluye

- **Ajustes y perfiles**: catálogo reversible de rendimiento, red, sistema y debloat, con insignias de riesgo y perfil listo para gaming y baja latencia.
- **Modo Turbo y reglas**: prioriza el juego activo (CPU, hilo principal, E/S y sin EcoQoS) y aplica prioridad/afinidad guardadas por programa sin pisar cambios manuales en la misma sesión.
- **GPU NVIDIA (NVAPI)**: telemetría, curvas de ventilador y curva V/F real leída de la tarjeta (127–133 escalones), verificación tras escribir y bloqueo automático de ventilador en portátiles por seguridad.
- **Limpieza y RAM**: limpieza de temporales y liberación segura de memoria en segundo plano cuando el uso de CPU está bajo.

## Compilar

Necesitas el SDK de .NET 11 (con soporte de Windows) e Inno Setup 6 o superior para generar el instalador:

```powershell
pwsh -File ./build-release.ps1
```

El script genera ambas entregas por separado (`publish/win-x64` para el instalador y `publish/portable-win-x64` con el marcador `.portable` para el ZIP) para que no se mezclen los modos.

Para validar la detección de modo instalado/portátil:

```powershell
dotnet run --project tests/GearShift.ModeTests/GearShift.ModeTests.csproj
```

## Estructura

```text
GearShift.slnx              # Solución principal (.NET 11)
build-release.ps1           # Publica, empaqueta el ZIP portátil y compila el instalador
src/GearShift/
├── Assets/                 # Iconos y fuente Inter embebida
├── Converters/             # Convertidores XAML
├── Models/                 # Modelos de configuración, GPU, ajustes y procesos
├── Services/               # Motor, NVAPI, respaldos, Turbo, RAM y limpieza
├── Setup/                  # Script de Inno Setup y marcador .installed
├── Themes/                 # Estilos y pinceles WPF
├── Tweaks/                 # Catálogo de ajustes y perfiles
├── ViewModels/             # ViewModels parciales por dominio
└── Views/                  # Páginas, diálogos y controles WPF (gráficas y medidores)
tests/GearShift.ModeTests/  # Pruebas de detección de modo instalado/portátil
```
