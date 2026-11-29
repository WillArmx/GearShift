# GearShift 1.1.0

Aplicación WPF para Windows 10/11: limpieza, liberación de RAM, ajustes del sistema y control de GPU NVIDIA. La versión portátil y el instalador incluyen .NET 8; no hace falta instalar el runtime aparte.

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

## Compilar

Requisitos: SDK de .NET 8 con targeting de Windows e Inno Setup 6 o posterior para el instalador.

Desde la raíz del repositorio:

```powershell
dotnet restore src/GearShift/GearShift.csproj
dotnet build src/GearShift/GearShift.csproj -c Release --no-restore
dotnet publish src/GearShift/GearShift.csproj -c Release -r win-x64 --self-contained true --no-restore -o publish/win-x64
```

Compilar el instalador con Inno Setup instalado en la ubicación habitual del usuario:

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe" src/GearShift/Setup/GearShift.iss
```

El instalador se genera en `src/GearShift/Setup/Output/GearShift-Setup-1.1.0.exe` y usa exactamente los archivos publicados en `publish/win-x64`.

## Estructura

```text
src/GearShift/
├── Models/          # Configuración y modelos GPU
├── Services/        # Limpieza, motor, NVAPI, respaldos y arranque
├── Tweaks/          # Catálogo y operaciones de ajustes
├── ViewModels/      # Estado y comandos de la interfaz
├── Views/           # Ventanas y controles WPF
├── Assets/          # Icono transparente y fuentes
└── Setup/           # Script del instalador
publish/win-x64/     # Salida portátil generada (no se versiona)
```

## Validación y límites

- La compilación y la generación del instalador son verificables sin hardware NVIDIA.
- Este repositorio no incluye actualmente un proyecto de pruebas automatizadas.
- No se ha comprobado cada modelo de GPU ni cada controlador. La disponibilidad real de ventilador, relojes y V/F depende del hardware y de NVAPI.
- La ejecución de Full Remove debe probarse en una VM desechable antes de una publicación general; no se ejecuta sobre el sistema de desarrollo.
