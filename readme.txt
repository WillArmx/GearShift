================================================================================
  GearShift 1.1.0 - Ajustes, limpieza y control de GPU para Windows 10/11
================================================================================

INSTALACION Y DESINSTALACION
----------------------------

Ejecuta el instalador. GearShift se instala en Program Files\GearShift.

Durante la desinstalacion eliges entre:

  * Eliminar todo (Full Remove): detiene el motor, retira el arranque y
    restaura los ajustes que tienen respaldo, incluidos ventilador, relojes
    y curva V/F compatibles. Despues elimina configuracion y datos.

    Si una restauracion necesaria falla, puedes reintentar o cancelar; no se
    borran los respaldos para ocultar el error. Las aplicaciones que ya se
    desinstalaron no se pueden reinstalar automaticamente.

  * Conservar ajustes (Keep tweaks): elimina la aplicacion pero conserva el
    estado actual, la configuracion y los respaldos. El motor se detiene y
    su arranque se retira, asi que ya no mantiene las curvas en segundo plano.


VERSION PORTATIL
----------------

Descomprime publish/win-x64 en cualquier sitio y ejecuta GearShift.exe.
Manten todas las DLL junto al ejecutable.

- No instala el motor ni crea tareas programadas.
- Guarda los ajustes junto al ejecutable.


REQUISITOS
----------

- Windows 10 u 11 de 64 bits.
- Para controlar una GPU NVIDIA: driver con NVAPI y permisos de administrador.
- El control manual del ventilador permanece bloqueado en portatiles.


LICENCIA
--------

Vease el archivo LICENSE incluido.

================================================================================
