# OCTOPATH TRAVELER · Tracker

**[Español](#español)** · **[English](#english)**

---

## Español

Herramienta para completar al 100 % **OCTOPATH TRAVELER** (PC/Steam). Muestra qué te falta en la zona donde estás, qué se puede perder para siempre y cómo vas con los logros.

**Es solo de consulta: no modifica tu partida.**

> 🤖 **Hecho con IA:** las mejoras de esta versión se programaron con **Claude**, la IA de Anthropic, dirigidas y probadas por Teriforge. El programa original en el que se basa es obra de sus autores.

### Qué hace

- **Seguimiento en vivo:** con el juego abierto, detecta la zona en la que estás y actualiza cofres y debilidades sin que tengas que guardar.
- **Zona:** todo lo pendiente en cada lugar: cofres, objetos ocultos, enemigos, objetos, PNJ y misiones.
- **Perdibles:** una lista con lo que se puede perder para siempre y cuándo conseguirlo.
- **Mapas:** planos con cofres, objetos ocultos, puntos de guardado, jefes y tu posición. Se generan en tu PC a partir de tu propio juego.
- **Coleccionista:** el botón *📍 ¿Dónde?* dice en qué sitios se consigue cada objeto y con qué probabilidad.
- **Misiones secundarias:** las 101, con requisitos, recompensa y dónde está cada PNJ.
- **Modo compacto:** ventanas pequeñas sobre el juego, que también se manejan con el mando.
- **Nueve idiomas:** español, inglés, francés, alemán, italiano, japonés, coreano y chino simplificado y tradicional.

La descripción completa está en [docs/DESCRIPCION.md](docs/DESCRIPCION.md).

### Cómo se usa

1. Descarga `OctopathTraveler-Tracker.exe` desde **Releases** y ábrelo. No necesita instalación.
2. Marca **Seguimiento en vivo** en la pestaña *Básico*. **No tienes que cargar ni subir ningún archivo:**
   - Con el juego abierto, muestra la partida que estás jugando y se actualiza sola.
   - Con el juego cerrado, busca y abre la partida guardada más reciente.

Si quieres ver otra partida, puedes abrirla a mano o arrastrarla a la ventana. Todo ocurre en tu PC; el programa no envía tu partida a ningún sitio.

> **Aviso de Windows:** el ejecutable no está firmado, así que SmartScreen puede avisar al abrirlo. Si prefieres no usarlo, puedes compilarlo tú con los pasos de abajo.

### Requisitos y límites

- Windows de 64 bits.
- El seguimiento en vivo solo funciona con la versión de Steam. Lee la memoria del juego, sin escribir en ella.
- El modo compacto necesita el juego en ventana o sin bordes.
- Algunas notas de la comunidad solo están en español y en inglés.

### Compilar

Necesitas Windows y el [SDK de .NET 9](https://dotnet.microsoft.com/download).

```powershell
dotnet publish OctopathTraveler/OctopathTraveler.csproj -c Release -f net9.0-windows7.0 -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishFileExtension=.exe -o dist
```

---

## English

A tool to help you 100% **OCTOPATH TRAVELER** (PC/Steam). It shows what you are missing in your current area, what can be lost forever, and your progress towards the achievements.

**It is read-only: it does not modify your save.**

> 🤖 **AI-made:** the improvements in this version were coded with **Claude**, Anthropic's AI, directed and tested by Teriforge. The original program it builds on is the work of its own authors.

### Features

- **Live tracking:** while the game is running, it detects your current area and updates chests and weaknesses without saving.
- **Area view:** everything left in each place: chests, hidden items, enemies, items, NPCs and quests.
- **Missables:** one list of what can be lost forever and when to get it.
- **Maps:** floor plans with chests, hidden items, save points, bosses and your position. They are generated on your PC from your own copy of the game.
- **Collector:** the *📍* button on each item lists every place where you can get it, with drop rates.
- **Side quests:** all 101, with requirements, rewards and where each NPC is.
- **Compact mode:** small windows on top of the game, also usable with a gamepad.
- **Nine languages:** Spanish, English, French, German, Italian, Japanese, Korean, and Simplified and Traditional Chinese.

### How to use it

1. Download `OctopathTraveler-Tracker.exe` from **Releases** and open it. There is nothing to install.
2. Turn on **Live tracking** in the first tab. **You do not have to load or upload any file:**
   - While the game is running, it shows the game you are playing and updates by itself.
   - When the game is closed, it finds and opens your most recent save.

To look at a different save, open it by hand or drop it onto the window. Everything happens on your PC; the program does not send your save anywhere.

> **Windows warning:** the executable is not signed, so SmartScreen may warn you when you open it. If you would rather not use it, you can build it yourself with the command in the *Compilar* section above (Windows and the .NET 9 SDK are required).

### Requirements and limits

- 64-bit Windows.
- Live tracking only works with the Steam version. It reads the game's memory and never writes to it.
- Compact mode needs the game in windowed or borderless mode.
- Some community notes are only available in English and Spanish.

---

## Créditos / Credits

El creador original es turtle-insect; **Teriforge** hizo las mejoras de la versión actual. Este proyecto es una versión modificada en 2026 de **[OctopathTraveler-SaveDataEditor](https://github.com/LoneWindG/OctopathTraveler-SaveDataEditor)**, de LoneWindG, basado a su vez en el editor original de **[turtle-insect](https://github.com/turtle-insect/OctopathTraveler)**. Se quitaron las funciones de editar la partida y se añadió todo el seguimiento.

*The original creator is turtle-insect; Teriforge made the improvements in the current version. This is a version, modified in 2026, of LoneWindG's OctopathTraveler-SaveDataEditor, itself based on turtle-insect's original editor. The save-editing features were removed and the tracking features were added.*

Datos y agradecimientos / Data and thanks:

- [Octopath Traveler Resource](https://docs.google.com/spreadsheets/d/14Kz5mTAYdxqdgjbkbotAMGC2aoiJBbrBUiLeh8Pwu0Q), [TreasureStates](https://docs.google.com/spreadsheets/d/1WGN0166crI5IbnJ4QADnLiNHrL2FUr0MVFqmWH7dBRg) y/and [Monsters ID List](https://docs.google.com/spreadsheets/d/1O1OYHmLNsUcak5dByXbmEFDaxIbp-mDSHGC6j92P5ho)
- [SUDALV92/OctopathTraveler-TreasureChests-](https://github.com/SUDALV92/OctopathTraveler-TreasureChests-)
- [gen212](https://github.com/gen212/OctopathTraveler), [januwA/gvas-converter](https://github.com/januwA/gvas-converter)
- [SleepyPrince](https://gbatemp.net/members/sleepyprince.94652/) y/and [Takumah](https://gbatemp.net/members/takumah.456165/), en/on [GBAtemp](https://gbatemp.net/threads/octopath-traveler-save-editing.511125/)
- [八方旅人全成就指南](https://steamcommunity.com/sharedfiles/filedetails/?id=2795091350), [八方旅人宝箱状态对照说明](https://tieba.baidu.com/p/7822253075)
- [MiniExcel](https://github.com/mini-software/MiniExcel)
- `Accessibility.dll` es un componente de Microsoft .NET / *is a Microsoft .NET component*

## Licencia / License

[GPLv3](LICENSE), igual que el proyecto original / *same as the original project*.

Proyecto de aficionados sin relación con Square Enix. OCTOPATH TRAVELER y sus nombres pertenecen a sus propietarios. No incluye archivos del juego; los nombres y datos sueltos sirven solo de referencia.

*Fan project, not affiliated with Square Enix. OCTOPATH TRAVELER and its names belong to their respective owners. No game files are included; individual names and data are for reference only.*
