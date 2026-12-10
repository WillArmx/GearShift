# GearShift 1.1.0

Aplicación WPF para Windows 11 (objetivo principal); Windows 10 recibe soporte secundario y no recibe los ajustes exclusivos de Windows 11: limpieza, liberación de RAM, ajustes del sistema y control de GPU NVIDIA. La versión portátil y el instalador incluyen .NET 11; no hace falta instalar el runtime aparte.

## Uso

### Portátil

Descomprime el paquete, conserva `GearShift.exe` junto a todas sus DLL y ejecuta el programa como administrador.

- No instala el motor ni crea arranque automático.
- Guarda su configuración junto al ejecutable.
- No es un ejecutable único: no separes el EXE de las DLL.

### Instalado

El instalador coloca GearShift en `Program Files\GearShift`. El motor y el arranque con Windows son opcionales. La configuración se guarda en `%AppData%\GearShift`; los respaldos compartidos, en `%ProgramData%\GearShift`.

Al desinstalar:

- **Full Remove**: detiene el motor, retira el arranque, restaura los ajustes que tienen un respaldo válido y después elimina configuración y datos. Si una restauración necesaria falla, la desinstalación se cancela para no borrar la información de recuperación. Las aplicaciones ya desinstaladas no se pueden reinstalar automáticamente.
- **Keep tweaks**: conserva el estado actual, la configuración y los respaldos. El motor se detiene y su arranque se retira, por lo que GearShift deja de mantener las curvas en segundo plano.

## GPU NVIDIA

- Detecta todos los adaptadores NVIDIA expuestos por NVAPI. La GPU seleccionada se guarda y es la misma que utiliza el motor persistente.
- Para evitar escrituras en el adaptador equivocado, restaura los valores predeterminados antes de cambiar de GPU si hay control manual, relojes o V/F activos.
- Los respaldos se guardan por adaptador. Un cambio manual se rechaza si no se puede guardar una línea base válida.
- En portátiles, la edición manual del ventilador está bloqueada por seguridad. La telemetría disponible sigue visible.
- Los controles que el driver no admite aparecen como no disponibles; no se generan lecturas ni curvas ficticias.
- El motor mantiene la configuración confirmada tras cerrar la interfaz. Una restauración incompleta no se presenta como correcta.
- Los perfiles guardan la curva del ventilador y los relojes juntos. Al aplicar uno, se usan las mismas rutinas que los botones de «Aplicar», así que el motor reaplica ese perfil al iniciar Windows. Borrar un perfil no cambia los ajustes activos.

## Centro de control

- Lista los procesos con memoria, CPU, prioridad y estado. Permite suspender, reanudar, vaciar la memoria de trabajo, abrir la ubicación y finalizar el proceso con sus secundarios.
- Las reglas permanentes guardan una prioridad y un conjunto de núcleos para un programa. El motor las aplica cada vez que el proceso aparece y cada proceso se ajusta una sola vez: si cambias su prioridad a mano, GearShift no la vuelve a pisar hasta que el programa se abra de nuevo.
- Sin reglas guardadas, GearShift no cambia la prioridad ni los núcleos de ningún proceso. Los procesos críticos y del sistema quedan fuera.

### Curva tensión / frecuencia

- La curva se lee de la GPU con NVAPI (127–133 escalones reales). No hay curvas de fábrica inventadas: la línea discontinua de la gráfica es la curva detectada.
- Los puntos de control (2 a 8) se reparten uniformemente sobre los voltajes reales de la tarjeta. El voltaje de cada punto es fijo; solo se modifica su frecuencia.
- Los escalones intermedios conservan la curva detectada y reciben la interpolación del desplazamiento, de modo que una curva sin editar reproduce exactamente la de fábrica.
- El controlador ajusta las frecuencias a su propia rejilla (habitualmente 15 MHz). La interfaz muestra siempre el valor que el hardware acepta.
- Aplicar y revertir son independientes: la curva del ventilador, la curva V/F y los relojes/voltaje se guardan y se restauran por separado.
- Cada escritura se verifica leyendo de nuevo la curva; si el controlador no aplica el cambio, se restaura el estado anterior.

## Compilar

Requisitos: SDK de .NET 11 con targeting de Windows e Inno Setup 6 o posterior para el instalador.

La forma recomendada genera y verifica las dos entregas por separado:

```powershell
pwsh -File ./build-release.ps1
```

El script deja la publicación del instalador en `publish/win-x64`, crea una copia aislada en `publish/portable-win-x64`, añade `.portable` solo a esa copia y genera ambos artefactos. Esta separación es obligatoria: si `.portable` se añade a `publish/win-x64`, Inno Setup también lo instalaría y la aplicación instalada se identificaría por error como portátil.

No compiles el instalador a mano: el script es la única forma documentada de generar las dos entregas, porque la separación de marcadores es obligatoria. El instalador se genera en `src/GearShift/Setup/Output/GearShift-Setup-1.1.0.exe`, usa `publish/win-x64` e instala un marcador `.installed`. Ese marcador identifica la entrega instalada incluso si el usuario elige un directorio distinto de `Program Files`.

## Estructura

```text
build-release.ps1          # Publica, empaqueta y compila el instalador
src/GearShift/
├── Models/          # Configuración, GPU, ajustes y arranque
├── Services/        # Limpieza, motor, NVAPI, respaldos y arranque
├── Tweaks/          # Catálogo y operaciones de ajustes
├── ViewModels/      # Estado y comandos de la interfaz
├── Views/           # Ventanas, páginas y controles WPF
│   └── Controls/    # Gráficas y medidores dibujados en WPF
tests/                     # Pruebas sin dependencias externas
publish/win-x64/           # Salida consumida por el instalador (no se versiona)
publish/portable-win-x64/  # Salida de la entrega portátil (no se versiona)
```

## Validación y límites

- La compilación y la generación del instalador son verificables sin hardware NVIDIA.
- `tests/GearShift.ModeTests` valida la detección de entrega instalada/portátil sin dependencias externas:
  `dotnet run --project tests/GearShift.ModeTests/GearShift.ModeTests.csproj`.
- No se ha comprobado cada modelo de GPU ni cada controlador. La disponibilidad real de ventilador, relojes y V/F depende del hardware y de NVAPI.
- La ejecución de Full Remove debe probarse en una VM desechable antes de una publicación general; no se ejecuta sobre el sistema de desarrollo.
