# GearShift 2.7.1

Optimizador para Windows 11, con soporte básico de Windows 10. Está hecho en WPF y .NET 11. Reúne ajustes reversibles, limpieza, liberación de RAM, control de procesos y arranque, y afinado de GPU NVIDIA sin instalar runtimes aparte.

## Dos entregas

- **Portátil**: descomprime el ZIP y abre `GearShift.exe` como administrador. Todo queda en esa carpeta: no instala motor ni tareas. Si mueves el EXE, llévate también las DLL.
- **Instalador**: copia la app a `Program Files\GearShift`; la configuración va a `%AppData%\GearShift` y los respaldos a `%ProgramData%\GearShift`. Puede mantener el motor en segundo plano y arrancar con Windows. Al desinstalar eliges entre restaurar lo que tenga respaldo y borrar todo (**Full Remove**) o quitar la app dejando los ajustes (**Keep tweaks**).

## Qué trae

- **Ajustes y perfiles**: rendimiento, red, sistema y debloat. Cada cambio guarda el estado anterior cuando se puede revertir, y los perfiles marcan el riesgo. Incluye un ajuste de velocidad de descarga que revisa la ventana TCP, los búferes de red y la reserva QoS.
- **Turbo y reglas**: sube al juego que está en marcha (CPU, hilo principal, E/S y sin EcoQoS). Las reglas de prioridad y afinidad se aplican por programa.
- **GPU NVIDIA**: telemetría, curvas de ventilador y curva V/F leída de la tarjeta con NVAPI. La curva V/F usa puntos fijos cada 25 mV desde 450 mV y un límite de voltaje máximo que aplana la curva para undervolt y control térmico. Comprueba lo que escribe y bloquea el ventilador manual en portátiles por seguridad. La curva del ventilador usa histéresis para no ir dando saltos. En Ajustes puedes decidir si el motor reaplica la personalización de GPU al arrancar.
- **Limpieza y RAM**: una única optimización automática combina el recorte de working sets y la purga de la lista Standby cuando hay presión de memoria, la CPU está por debajo del 85 % y ha pasado al menos 1 minuto. Con un juego abierto protege el juego y sus procesos hijos, recorta solo procesos secundarios ocultos y conserva Standby para evitar tirones; nunca toca el compositor, el audio, el shell ni la ventana activa. También quedan disponibles la limpieza manual y la purga de Standby.
- **Reposo**: el motor no carga NVAPI si no hay curvas activas, reutiliza la detección de procesos y solo mira telemetría en las páginas que la enseñan.

## Idioma

La interfaz está disponible en español e inglés. El selector de **Ajustes → Idioma de la interfaz** cambia al instante, sin reiniciar, los textos de la interfaz, los diálogos y los nombres y descripciones de ajustes y perfiles. Los mensajes nuevos (estado, avisos y registro) usan el idioma activo; las entradas ya generadas conservan el idioma con el que se mostraron.

## Compilar

Hace falta el SDK de .NET 11 e Inno Setup 6 o superior.

```powershell
pwsh -File ./build-release.ps1
```

Salen dos entregas separadas: `publish/win-x64` para el instalador y `publish/portable-win-x64` para el ZIP. El ZIP lleva `.portable` y la instalación `.installed`, así que no se mezclan.

Para cambiar la versión (formato Major.Minor.Revision) antes de compilar:

```powershell
pwsh -File ./bump-version.ps1 2.6.2      # versión explícita
pwsh -File ./bump-version.ps1 -Part Revision
```

Actualiza `GearShift.csproj`, el instalador Inno Setup y los readmes en un solo paso; la versión que se ve dentro de la app se lee del ensamblado, así que no hay literales que mantener.

Prueba rápida de los modos y de las comprobaciones internas:

```powershell
dotnet run --project tests/GearShift.ModeTests/GearShift.ModeTests.csproj
dotnet run --project tests/GearShift.AuditTests/GearShift.AuditTests.csproj
```

Para revisar la interfaz sin guardar cambios en la configuración real: `GearShift.exe --ui-shot=<carpeta>` (acepta `--theme=dark|light`, `--ui-shot-width=<px>` y `--ui-shot-height=<px>`). Un build de depuración con `-p:SkipElevation=true` no pide administrador.

## Estructura

```text
GearShift.slnx              # Solución principal (.NET 11)
bump-version.ps1            # Actualiza Major.Minor.Revision en proyecto, instalador y readmes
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
tests/GearShift.AuditTests/ # Comprobaciones de robustez, efectos, motor de juego y fase 3
```
