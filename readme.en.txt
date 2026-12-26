GearShift 2.7.2 - Optimizer, cleanup and GPU control for Windows 10/11
======================================================================

WHAT IT DOES
------------
Brings together performance and low-latency tweaks, cleanup, memory freeing,
process and startup control, and NVIDIA GPU tuning. Most tweaks save the
previous state so they can be reverted.

INSTALLATION
------------
The installer copies GearShift to Program Files\GearShift and lets you enable
the background engine and startup with Windows. Configuration lives in
%AppData%\GearShift and backups in %ProgramData%\GearShift.

When uninstalling you can choose:
  * Full Remove: stops the engine, removes startup, restores tweaks that have a
    backup (including fan, clocks and V/F curve) and deletes the configuration.
    If something fails, you can retry or cancel without losing the backups.
  * Keep tweaks: removes the program and stops the engine, but keeps settings
    and backups as they are.

PORTABLE VERSION
----------------
Extract the ZIP to any folder and open GearShift.exe as administrator.
Do not separate the EXE from its DLLs. Configuration is saved in the same
folder and no tasks or resident engine are installed.

REQUIREMENTS
------------
- Windows 10 or 11 (64-bit).
- To control an NVIDIA GPU: a driver with NVAPI and administrator permissions.
- On laptops, manual fan control is locked for safety.

LICENSE
-------
See the LICENSE file included with the application.
