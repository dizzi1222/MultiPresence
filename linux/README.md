# Bloodborne Presence (Linux)

Discord Rich Presence para Bloodborne en Linux, edición de scope limitado de este fork.

El build de Windows lee los valores de Bloodborne desde la memoria de `bb-probe.exe`. Eso no
existe en Linux y no hay tabla de offsets pública, así que esta edición conserva solo lo que
sí se puede sostener: **detectar el juego y decir en Discord qué edición corre y desde cuándo**.

```text
Bloodborne                 ← nombre de la aplicación de Discord (Bloodborne)
In game · Hunter's Atlas   ← edición deducida de la entrada .desktop
00:42 transcurridos
```

## Qué hace y qué no

- **Sí** detecta el juego (`bb-probe`, el mismo proceso que usa bbport en Windows) y su launcher.
- **Sí** distingue la edición (`atlas` u `oficial`) leyendo la entrada `.desktop` con la que se
  lanzó y el entorno del proceso (`BBPORT_EDITION`, `BB_DATA_DIR`).
- **Sí** muestra el tiempo jugando y limpia la tarjeta al salir.
- **No** lee memoria ni muestra zona, vitalidad o jefes.
- **No** añade otros juegos: el resto de MultiPresence sigue siendo el build de Windows.

## Detección sin rutas fijas

El juego se define por estas dos entradas, que puedes cambiar en la configuración:

- `~/.local/share/applications/bloodborne-bbport.desktop`
- `~/.local/share/applications/bloodborne-oficial.desktop`

De cada `Exec=` se toma la edición (`BBPORT_EDITION`, `atlas` si falta) y, si la hay, la
carpeta de datos (`BB_DATA_DIR`). Nada de rutas de tu equipo está escrito en el código: si
mueves el AppImage o renombras la entrada, basta con editar `desktop_files`.

## Instalación

1. Descarga `BloodbornePresence-x86_64.AppImage` del release.
2. Hazlo ejecutable y ejecútalo una vez:

   ```sh
   chmod +x BloodbornePresence-x86_64.AppImage
   ./BloodbornePresence-x86_64.AppImage --install
   ```

   `--install` copia el AppImage a `~/.local/bin/bloodborne-presence.AppImage` y crea
   `~/.config/autostart/bloodborne-presence.desktop`, así que arranca con la sesión.
3. Comprueba qué ve:

   ```sh
   ~/.local/bin/bloodborne-presence.AppImage --check
   ```

   ```text
   Desktop entries: 2
     atlas    Bloodborne Atlas (bbport)
              exec=/home/diego/.local/bin/bloodborne
              data=-
     oficial  Bloodborne (oficial, Seamless co-op)
              exec=env BBPORT_EDITION=oficial /home/diego/.local/bin/bloodborne
              data=-
   Running: nothing
   Discord: /run/user/1000/discord-ipc-0
   ```

`--uninstall` quita el autostart y la copia. Requiere Discord de escritorio y `python3` (viene
en cualquier Linux de escritorio); el navegador no expone el socket local.

## Configuración

`~/.config/bloodborne-presence/config.json` se crea en el primer arranque:

| Campo | Uso |
|--|--|
| `app_id` | Aplicación de Discord. Por defecto la de Bloodborne del build de Windows |
| `desktop_files` | Entradas que definen el juego y su edición |
| `poll_seconds` | Cada cuánto mira los procesos (4 s) |
| `details`, `large_image`, `large_text` | Texto y arte de la tarjeta |
| `small_image`, `small_text` | Icono de la esquina |
| `edition_labels` | Nombre que se muestra por edición |

El arte se toma de las mismas URLs que `MultiPresence/Config/Bloodborne.json`. Si Discord
rechaza las imágenes, la tarjeta se publica solo con texto en vez de fallar.

## Desarrollo

```sh
python3 test_presence.py       # 12 pruebas, con un Discord falso por socket
./build-appimage.sh            # dist/BloodbornePresence-x86_64.AppImage
```

Las pruebas cubren el parseo de las entradas, la elección de edición, la tarjeta y las tramas
del IPC de Discord, incluido el caso de que rechace el arte. No necesitan ni el juego ni
Discord abiertos.
