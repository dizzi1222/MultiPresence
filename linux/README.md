# MultiPresence para Linux

El MultiPresence de Windows portado a Linux como programa nativo: las mismas integraciones,
una ventana de estado e icono en la bandeja, en un AppImage que no necesita instalar nada.

## Instalar

1. Descarga `MultiPresence-x86_64.AppImage`, dale permiso de ejecución y ábrelo.
2. En el primer arranque se copia a `~/.local/share/MultiPresence/app/` y añade
   **MultiPresence** al menú de aplicaciones. Desde ahí se abre siempre.
3. Marca **Iniciar con la sesión** si lo quieres siempre activo.

Requiere Discord de escritorio (nativo, Flatpak o Snap; la web no expone el socket).

## Qué hace

La ventana muestra si Discord está abierto, el juego detectado, la tarjeta tal como se publica y
un registro. Cerrarla lo deja en la bandeja; abrirlo otra vez desde el menú la vuelve a mostrar.
El icono tiene el mismo menú que en Windows: juego activo, lista negra, notificaciones,
actualizaciones, carpeta de configuración, servidor de Discord, inicio con la sesión y salir.

## Juegos

- **Bloodborne (bbport, nativo):** lee la zona, la vida, el nivel y el combate con jefe; ver
  [Bloodborne](#bloodborne). Es la integración probada en Linux.
- **Juegos de Steam con Proton:** se detectan por el nombre del `.exe` y usan sin cambios las
  integraciones de Windows, que leen su memoria. No están verificadas en juego en Linux.
- **No disponibles:** Diablo IV, Overwatch y Temtem: Swarm (usan un host de Steam de Windows).
- **Elden Ring:** como en Windows, solo sin Easy Anti-Cheat.

La memoria se lee **solo en lectura**. Hace falta `kernel.yama.ptrace_scope=0` (el valor de
Fedora y Bazzite). Con `1` (Ubuntu) los juegos se detectan, pero sin detalles; la ventana lo avisa.
Los títulos de ventana que necesitan Mega Man 11, Persona 5 Strikers y Cemu usan `xprop`.

## Bloodborne

Requiere el ejecutable **1.09** (se verifica antes de leer). Con otra versión se publica solo
`In Game · edición`.

| Situación | Tarjeta por defecto | Estado en `Bloodborne.json` |
|--|--|--|
| En el mundo | `Central Yharnam` / `Level 12 · HP 320/600 · Hunter's Atlas` | `Default` |
| Barra de jefe visible | `Fighting Cleric Beast` / `Central Yharnam · HP 320/600 · Level 12` | `Boss` |
| Título o cargando | `Bloodborne` / `In Menus · Hunter's Atlas` | `Menu` |
| Solo el launcher | `Bloodborne` / `At Launcher · Hunter's Atlas` | `Launcher` |

Al pasar el ratón por el icono pequeño salen los ecos de sangre y la perspicacia. La zona, el
jefe o el nivel se actualizan al momento; la vida, cada pocos segundos.

Placeholders: `{area}`, `{boss}`, `{hp}`, `{maxhp}`, `{level}`, `{echoes}`, `{insight}`,
`{edition}`, `{state}`. La edición (Hunter's Atlas u oficial) sale de `BB_DATA_DIR` /
`BBPORT_EDITION`, lo que fijan tus entradas del menú. Si editaste `Bloodborne.json`, se conserva:
bórralo para recibir los estados nuevos.

La memoria de la 1.09 la documentaron [bbhost](https://github.com/droogie/bbhost),
[Lantern Engine](https://github.com/Awakenchan/LanternEngine) y
[Hunter's Atlas](https://github.com/MikeTat1988/HuntersAtlas); el lector de aquí es propio.

## Archivos

| Ruta | Contenido |
|--|--|
| `~/.local/share/MultiPresence/Assets/Config/` | Plantillas editables, las mismas que en Windows |
| `~/.local/share/MultiPresence/Logs/` | Registro |
| `~/.local/share/applications/multipresence.desktop` | Entrada del menú (si la ocultas, sigue oculta) |
| `~/.config/autostart/multipresence.desktop` | Inicio con la sesión |

## Línea de comandos

`--check` (qué detecta y qué lee de Bloodborne, sin publicar), `--version`, `--install`,
`--uninstall`, `--minimized`.

## Compilar y probar

```sh
./build-appimage.sh      # dist/MultiPresence-x86_64.AppImage y SHA256SUMS.txt
unshare -Urpf --mount-proc dotnet run --project MultiPresence.Linux.Tests -c Release
```

`build-appimage.sh` descarga el SDK de .NET 10 y `appimagetool` si faltan. `unshare` aísla las
pruebas de los procesos reales; sin él, las de detección se saltan si hay un juego abierto.

## Cómo está portado

`../MultiPresence` (Presence, Models, detección, plantillas) se compila tal cual. `Platform/`
sustituye lo que daba Windows y `App/` sustituye la bandeja de WinForms:

| Windows | Linux |
|--|--|
| `System.Diagnostics.Process` | `/proc` (los procesos de Proton se llaman como en Windows) |
| `ReadProcessMemory`, `VirtualQueryEx` | `process_vm_readv`, `/proc/<pid>/maps` |
| Títulos de ventana | `xprop` |
| Registro / tarea programada | Autostart XDG |
| `Updater.exe` | Descarga verificada de releases `linux-vX.Y.Z` |

Los únicos cambios en el código compartido: `Hypervisor.cs` omite sus llamadas a `kernel32` en
Linux y `PHAS.cs` usa `ProcessModule` sin calificar. Las pruebas comprueban que ninguna
integración acabe usando el `Process` de .NET tras fusionar cambios de upstream.
