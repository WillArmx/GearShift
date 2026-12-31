# Manual Test Checklist — GearShift GPU & UX

> **Nota de seguridad:** Nunca ejecutar tweaks, debloats, limpieza o escrituras GPU en la
> máquina de desarrollo sin permiso explícito. Usar VMs disposable o mocks para todas las
> pruebas que modifiquen el sistema.

## 1. GPU Startup Guard (GpuStartupGuard)

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 1.1 | Aplicar perfil en arranque → reiniciar durante ventana de 120 s | Al iniciar, marcador presente → no se aplica, se deshabilita aplicar-en-arranque, se avisa al usuario | ⬜ |
| 1.2 | Aplicar perfil estable → esperar 120 s sin incidentes → reiniciar | Perfil se aplica normalmente, marcador limpio | ⬜ |
| 1.3 | Dos incidentes (TDR/apagado inesperado) mientras perfil activo | Aplicar-en-arranque se deshabilita automáticamente | ⬜ |
| 1.3b | Un solo incidente | Aplicar-en-arranque sigue habilitado (contador = 1) | ⬜ |
| 1.4 | Archivo de marcador corrupto (JSON inválido) | Motor inicia sin bloqueo, ignora marcador, continúa con valores de stock | ⬜ |
| 1.5 | Cambio de GPU o versión de controlador | Se fuerza revalidación del perfil guardado | ⬜ |
| 1.6 | Modo seguro (Safe Mode) | Saltar escrituras GPU, mostrar aviso | ⬜ |
| 1.7 | Engine kill repentino durante apply | Al reiniciar, marcador todavía presente → no reaplicar | ⬜ |
| 1.9 | Elegir un perfil de arranque y reiniciar Windows | El motor aplica los valores de ese perfil, no los últimos usados | ⬜ |
| 1.10 | Sin perfil elegido, ajuste aplicado, apagado forzado dentro de los 120 s | Al volver a iniciar no se aplica nada y la opción queda desactivada | ⬜ |
| 1.11 | Reiniciar o apagar Windows con normalidad, dos veces, con un perfil activo | No cuenta como incidencia; el perfil se sigue aplicando | ⬜ |
| 1.12 | Terminar el motor a la fuerza en los primeros 120 s con la curva activa y volver a iniciarlo sin reiniciar Windows | El ventilador vuelve al automático; no queda fijo en el último nivel | ⬜ |
| 1.13 | Solo curva de ventilador, apagado forzado al minuto de iniciar sesión | La curva se sigue aplicando en el siguiente inicio | ⬜ |
| 1.14 | Detener el motor nada más iniciarlo | El siguiente inicio no lo trata como un bloqueo | ⬜ |
| 1.15 | Cambiar la hora de Windows durante la validación de un perfil | La validación termina con normalidad | ⬜ |
| 1.8 | Bypass manual documentado | Existe procedimiento documentado para desbloquear apply-en-arranque si queda en estado bloqueado | ⬜ |

## 2. Fan Curve — Permanent Endpoints

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 2.1 | Abrir pestaña GPU, curva de ventilador | Primer punto a 30 °C (temp fija), último a 100 °C (temp fija) | ⬜ |
| 2.2 | Intentar editar temperatura del primer/último punto | Campo de temperatura deshabilitado (IsReadOnly) | ⬜ |
| 2.3 | Intentar eliminar primer o último punto | No se puede eliminar (puntos permanentes) | ⬜ |
| 2.4 | Editar % de ventilador de punto extremo | Se permite editar el porcentaje | ⬜ |
| 2.5 | Arrastrar punto intermedio más allá del extremo | Temperaturas se mantienen estrictamente ordenadas | ⬜ |
| 2.6 | Crear curva no monótona (ventilador baja al subir temp) | Curva se corrige automáticamente para ser monótona | ⬜ |
| 2.7 | Guardar perfil con puntos extremos | Puntos extremos persisten con temperatura fija | ⬜ |
| 2.8 | Versión portátil: minimizar la ventana con la curva activa y calentar la GPU | El ventilador sigue la curva mientras la ventana está minimizada | ⬜ |
| 2.10 | Versión portátil: aplicar una curva V/F con la curva de ventilador activa | La GPU no queda marcada como averiada y el ventilador sigue la curva después | ⬜ |
| 2.9 | Tarjeta con más de un controlador de ventilador, curva fija al 100 % | Todos los ventiladores suben, no solo el primero | ⬜ |

## 3. Curve Interaction — Keyboard Shortcuts

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 3.1 | Flecha Izq/Der sobre gráfico con foco | Selecciona punto anterior/siguiente | ⬜ |
| 3.2 | Flecha Arr/Ab sobre punto seleccionado | Mueve punto 1 paso (YStep) | ⬜ |
| 3.3 | Shift + Flecha Arr/Ab | Mueve punto 10 pasos | ⬜ |
| 3.4 | Esc durante arrastre | Cancela arrastre, deselecciona | ⬜ |
| 3.5 | Teclas sin foco en el gráfico | No responden (solo con foco) | ⬜ |
| 3.6 | Ctrl + Enter | Aplica la curva | ⬜ |
| 3.7 | Enter sobre punto seleccionado | Modo edición de valor | ⬜ |
| 3.8 | Shift + Enter | Modo edición de offset para toda la curva | ⬜ |
| 3.9 | Space sobre punto seleccionado | Aplana todo a la derecha a ese valor | ⬜ |
| 3.10 | L sobre punto de voltaje (VF) | Intenta bloquear/desbloquear (aviso si no soportado) | ⬜ |

## 4. Curve Interaction — Modifier Drags

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 4.1 | Arrastrar un punto (sin modificador) | Mueve solo ese punto | ⬜ |
| 4.2 | Shift + arrastrar punto | Desplaza toda la curva por el mismo delta Y | ⬜ |
| 4.3 | Ctrl + arrastrar punto | Inclina la curva alrededor de un extremo fijo | ⬜ |
| 4.4 | Monotonía después de cualquier arrastre | Ventilador nunca baja al subir temperatura | ⬜ |

## 5. Undo/Redo (Ctrl+Z / Ctrl+Y)

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 5.1 | Modificar un punto, luego Ctrl+Z | Curva vuelve al estado anterior, HintText muestra "Deshacer" | ⬜ |
| 5.2 | Ctrl+Z después de Ctrl+Z | Deshace múltiples pasos en orden inverso | ⬜ |
| 5.3 | Ctrl+Y después de Ctrl+Z | Rehace el último deshacer | ⬜ |
| 5.4 | Ctrl+Z sin cambios previos | No hace nada, HintText muestra "No hay nada que deshacer" | ⬜ |
| 5.5 | Ctrl+Y sin deshaceres previos | No hace nada, HintText muestra "No hay nada que rehacer" | ⬜ |
| 5.6 | Modificar después de deshacer | La pila de rehacer se limpia | ⬜ |
| 5.7 | Arrastrar un punto V/F con desplazamiento global de +60 MHz | Solo cambia ese punto; el resto de la curva no sube | ⬜ |

## 6. Hint Line & Tooltips

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 5.1 | Mantener Shift pulsado sobre gráfico | Línea de pista muestra "Seleccionar rango..." | ⬜ |
| 5.2 | Mantener Ctrl pulsado sobre gráfico | Línea de pista muestra "Inclinar curva..." | ⬜ |
| 5.3 | Arrastrar punto del ventilador | Tooltip muestra "XX °C → YY %" | ⬜ |
| 5.4 | Arrastrar punto de V/F | Tooltip muestra "XX mV → YY MHz" | ⬜ |
| 5.5 | Salir del gráfico con el ratón | Tooltip se oculta | ⬜ |

## 7. Tables — Delta Column

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 6.1 | Mover slider de offset global V/F | Columna Delta se actualiza en tiempo real con signo (+45 MHz) | ⬜ |
| 6.2 | Punto sin cambios (Delta = 0) | Mostrado con opacidad reducida (0.5) | ⬜ |
| 6.3 | Punto aplicado al hardware | Delta mostrado en negrita, opacidad 1 | ⬜ |
| 6.4 | Punto pendiente (editado, no aplicado) | Delta mostrado en cursiva, opacidad 0.85 | ⬜ |
| 6.5 | No inner scrollbars en tablas | Tabla se expande, solo el scroll del tab | ⬜ |

## 8. Buttons & Profiles

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 7.1 | Guardar perfil con nombre nuevo | Desplegable muestra el nombre guardado al seleccionarlo | ⬜ |
| 7.2 | Guardar perfil, reiniciar app | Nombre del perfil sigue visible en desplegable | ⬜ |
| 7.3 | Sobrescribir perfil existente | Se reemplaza sin duplicar entradas | ⬜ |
| 7.4 | Nombre de perfil vacío | Se rechaza con aviso | ⬜ |
| 7.5 | Nombre muy largo (>50 chars) | Se acepta y se muestra (con truncado si es necesario) | ⬜ |
| 7.6 | Nombre con caracteres no-ASCII (ñ, emoji, etc.) | Se acepta y se muestra correctamente | ⬜ |
| 7.7 | Nombres duplicados | Se permite o se avisa (según comportamiento definido) | ⬜ |
| 7.8 | Botón Reset | Tiene borde visible, estados hover/foco/deshabilitado con contraste suficiente | ⬜ |
| 7.9 | Botón Apply | Sigue siendo la acción primaria (estilo de acento) | ⬜ |

## 9. Apply at Startup — Moved to GPU Tab

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 8.1 | Abrir pestaña GPU | Se muestra tarjeta "Aplicar en arranque" con ComboBox de perfiles y estado | ⬜ |
| 8.2 | Abrir pestaña Settings | Ya NO aparece la casilla "Aplicar en arranque" | ⬜ |
| 8.3 | Seleccionar perfil en ComboBox | Se muestra qué perfil se aplicará y su estado (no validado / listo / deshabilitado tras caída) | ⬜ |
| 8.4 | Estado después de caída | Muestra "después de una caída" con razón | ⬜ |

## 10. UX/UI — Design Tokens

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 9.1 | Abrir cualquier ventana | No hay degradados decorativos, brillos, héroes oversized, emojis | ⬜ |
| 9.2 | Tamaños de fuente | Usan TypeCaption/TypeBody/TypeTitle/Display consistentes | ⬜ |
| 9.3 | Espaciado | Usa SpaceXs–SpaceXxl consistentes | ⬜ |
| 9.4 | Esquinas | Usan RadiusSm/Md/Lg consistentes | ⬜ |
| 9.5 | Navegación teclado | Tab recorre controles en orden lógico, foco visible | ⬜ |

## 11. Driver Limit Validation

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 11.1 | Aplicar desplazamiento de núcleo dentro de límites del driver | Se aplica sin advertencia | ⬜ |
| 11.2 | Aplicar desplazamiento fuera de límites del driver | Se clampea al límite del driver, se muestra advertencia en estado | ⬜ |
| 11.3 | Driver no expone límites (fallback) | Se usan límites hardcodeados (-300/+300 MHz núcleo, -1000/+1500 MHz memoria) | ⬜ |
| 11.4 | Voltaje fuera de rango del riel | Se clampea o se rechaza según capacidad del riel | ⬜ |

| 11.5 | Curva V/F → Resetear con memoria en +800 MHz | La memoria vuelve a 0 en la GPU, no solo en la interfaz | ⬜ |
| 11.6 | Página de Inicio o diagnóstico con un juego usando la GPU | La carga de GPU coincide con la del Administrador de tareas (no 0 %) | ⬜ |
| 11.7 | Perfil global NVIDIA: cambiar solo el límite de FPS y luego restaurar | El modo de energía y el resto no cambian; restaurar devuelve el estado inicial | ⬜ |
| 11.8 | Caché de sombreadores «Ilimitada» | El Panel de control de NVIDIA muestra el nuevo tamaño | ⬜ |

## 12. Safe Mode Bypass

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 12.1 | En modo seguro, estado muestra "Modo seguro: GearShift no escribe en la GPU esta sesión" | Botón de bypass visible | ⬜ |
| 12.2 | Clic en "Saltar modo seguro esta sesión" + confirmar | Bypass activado, estado cambia, GPU writes permitidas esta sesión | ⬜ |
| 12.3 | Reiniciar la app | Bypass se desactiva (no persistido) | ⬜ |
| 12.4 | Fuera de modo seguro | Botón de bypass no visible | ⬜ |

## 13. Build & Regression

| # | Prueba | Resultado esperado | Estado |
|---|--------|-------------------|--------|
| 10.1 | `dotnet build GearShift.slnx` | 0 warnings, 0 errors | ✅ |
| 10.2 | `dotnet run --project tests/GearShift.ModeTests` | Todas las pruebas pasan | ✅ |
| 10.3 | No hay referencias a `GpuFanMinimumFloor` | Eliminado completamente | ✅ |
| 10.4 | No hay referencias a `FloorTemperatureC` / `FloorPercent` | Eliminado completamente | ✅ |

## Notas para el probador

- Las pruebas 1.x, 2.x requieren una VM o hardware GPU real con NVAPI. No ejecutar en la máquina de desarrollo sin permiso.
- Las pruebas de hardware GPU van en una checklist separada para el propietario.
- Cualquier prueba que falle debe reportarse con capturas de pantalla y pasos exactos para reproducir.
