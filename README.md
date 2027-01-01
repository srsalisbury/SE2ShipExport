# SE2ShipExport

Turn a ship from **Space Engineers 2** into a 3D model, with one key. It is a plugin for the Steam version of the game.

Press **Shift+Minus** in a cockpit and you get:

- **3D models:** glTF (`.glb`) for websites and Blender, a lighter one for phones, and OBJ for other tools. With your
  paint, textures, armor, glowing lights and half-built blocks.
- **Studio pictures** and transparent front, back, side and top views.
- **A blueprint** drawn like an engineering drawing, with dimensions.
- **A website folder**, ready to upload, where visitors can turn the ship around.

It only reads the game's data. It writes nothing to your saves or to the game's files.

> **Before you run it:** this is an unofficial fan-made plugin, not made or supported by Keen Software House.
> A plugin is code that runs inside the game with the same access to your PC as any program you start, and it is not
> signed. Get it only from a source you trust, and back up any save you care about.

> **Before you publish an export:** the models are built from the game's own content, which belongs to Keen Software
> House. This project's licence does not cover them. Check Keen's current terms for fan content first.

## Install

You need Windows and Space Engineers 2 from Steam. The pictures also need Microsoft Edge (part of Windows) or Chrome.

### 1. Put the files in a folder

Download `SE2ShipExport_v<version>.zip` from the [Releases page](https://github.com/srsalisbury/SE2ShipExport/releases). You can also
[build it from source](#build-from-source).

Unzip it into a folder of its own that you can find again, for example:

```text
C:\SE2Plugins\SE2ShipExport\
    SE2ShipExport.dll        the plugin
    launch.cmd               double-click this to play
    web\                     the viewer and picture pages
    ...
```

- Any folder you can write to works, but **not the game's own folder**: the plugin doesn't need to be there.
- Keep all the files together. The plugin needs the ones next to it.
- Unzip first. It does not work from inside the zip.

### 2. Start the game with the plugin

The game loads the plugin only when it is started in one of these ways.

**With the launcher (easiest).** With Steam running, double-click **`launch.cmd`** in that folder. It finds the game and
starts it with the plugin. If Windows shows a warning, choose More info > Run anyway. If the launcher can't find Steam,
open PowerShell in the folder and run this once:
`powershell -ExecutionPolicy Bypass -File .\find-game.ps1 -SteamDir "<folder containing steam.exe>"`

**From Steam, every time.** In your Steam library, right-click Space Engineers 2 > Properties > General > Launch Options,
and paste this, with the quotes and your own folder:

```text
"-plugins:C:\SE2Plugins\SE2ShipExport\SE2ShipExport.dll"
```

### Turn it off, update or uninstall

- **Turn it off:** clear the Launch Options and start the game from Steam as usual.
- **Update:** close the game, then unzip the new version over the old files. Your settings are kept.
- **Uninstall:** clear the Launch Options and delete the folder.

## Export a ship

1. Load a single-player world and sit in the ship's cockpit. A line at the top of the screen names the export key and
   fades out after a few seconds.
2. Press **Shift+Minus**. The ship is copied over the next moments, a little per frame so the game keeps running
   smoothly. You can fly on right away.
3. A card on the right of the screen shows the progress. The 3D models are saved first; the card then says so while the
   pictures are made in the background, and turns green when everything is done. You can export more ships meanwhile: up
   to 4 wait in line.
4. Open `Documents\SE2ShipExport\<ship>_<time>\`:

| File or folder | What it is |
| --- | --- |
| `<ship>.glb` | the full model (glTF), for websites, Blender and other 3D tools |
| `<ship>_web.glb` | a lighter version for phones |
| `<ship>.obj`, `.mtl`, `textures\` | for tools that don't read glTF |
| `web\` | a website folder showing the ship, ready to upload |
| `shots\` | `studio_hero.png`, `poster.jpg`, five `ortho_*.png` views and `blueprint.png` |

The cockpit you sat in decides which way is forward, so "front" and "top" mean what they say.

**To look at the newest export on your PC,** double-click `tools\viewer-latest.cmd`. (`web\index.html` stays empty when
you open it from disk, because browsers block its scripts there. It works once uploaded.)

## Put a ship on a website

Upload the `web\` folder, for example to `ships/MyShip/` on your site, and paste the snippet from its `embed.html` into
your page:

```html
<iframe src="ships/MyShip/index.html" style="width:100%;aspect-ratio:16/9;border:0" allowfullscreen></iframe>
```

Nothing else is needed. [Using the exported files](docs/using-the-exports.md) covers the viewer's options,
`<model-viewer>`, three.js, hosting, Blender and 3D printing. (In the release zip it is `using-the-exports.md`.)

## Blueprint title, date and logo

By default the blueprint shows the ship's in-game name and the day it was drawn. To choose your own, create
`Documents\SE2ShipExport\blueprint.json`:

```json
{
  "logo": "logo.svg",
  "ships": {
    "My Ship Mk2": { "title": "My Ship", "class": "Light Fighter", "released": "2026-12-01" }
  }
}
```

- `"My Ship Mk2"` is the in-game name. `title`, `class` and `released` are what the blueprint shows. Leave out any you
  don't need.
- `logo` is an image file next to `blueprint.json`. It is drawn in the blueprint's ink colour.

New exports use it automatically. To redraw the blueprint of an existing export, without the game (this needs the
source code and the .NET SDK, see [below](#build-from-source)):

```powershell
tools\redraw-blueprint.cmd "C:\Users\<you>\Documents\SE2ShipExport\<ship>_<time>"
```

For an older export that has no `shots\blueprint-source.json`, add `--blocks <number>` with the block count.

## Key

| Default | What it does | Id for `keys.json` |
| --- | --- | --- |
| Shift+Minus (the `-` key next to `0`) | export the ship you are flying | `export` |

To change it, create `keys.json` next to `SE2ShipExport.dll`: `{"export": "Shift+Keyboard::P"}`.

## Known limits

- Tested in single player.
- A game update can break individual features, such as armor or lights. The plugin then switches those off and exports
  the rest; its log says which. Last checked against game version 4.1.1.97.
- Not exported: damage, grime and scratches on armor, flames and other particles. Moving parts are frozen in the pose
  they had.
- A `.glb` file can hold at most 4 GB. A ship that needs more gets no full `.glb`, and the card says so; the OBJ has no
  such limit. Above about 2 GB, browsers can't open the full `.glb`: the pictures are then made from the lighter one.
- Only the visible armor faces are exported, so the hull is a shell. Close it up before 3D printing.

## If something goes wrong

- **Nothing happens on Shift+Minus:** you must be sitting in a cockpit. Then look for "Plugin NOT loaded" in the
  game's log.
- **No pictures:** they need Edge or Chrome. The models are still saved.
- **Logs:** the plugin's is in `%APPDATA%\SpaceEngineers2\ShipExport\`, the game's in
  `%APPDATA%\SpaceEngineers2\Temp\Logs\`.
- **Reporting a problem:** attach the plugin's log, and say which game version you have. Logs can contain folder paths
  with your Windows user name.

## Build from source

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download) or newer and the game installed through Steam. The
build finds the game by itself and uses its DLLs in place; none are included here.

```powershell
git clone https://github.com/srsalisbury/SE2ShipExport.git
cd SE2ShipExport
.\deploy.cmd                 # build, copy to bin\Deploy, start the game with the plugin
.\deploy.cmd --no-launch     # the same without starting the game
dotnet test tests            # unit tests
powershell -ExecutionPolicy Bypass -File package.ps1    # the zip for players, in dist\
```

Close the game before you build and deploy: it locks the DLL. To also render the pictures in the tests, set the
environment variable `SE2SHOTS_GLB` to an exported `.glb`, and `SE2SHOTS_OUT` to a folder to keep them.

`tools\repack-web.cmd "<ship>.glb"` splits a full-detail `.glb` into smaller files (`scene.gltf`, `scene.bin`,
`textures\`) without lowering its detail, for hosts that limit the size of one file.

| Folder | What is in it |
| --- | --- |
| `Game\` | Everything that touches the game. Start with `Hooks.cs` (every feature and the game members it needs), then `ExportController.cs`. |
| `Model\`, `Textures\`, `Armor\`, `Writers\`, `Pictures\`, `Progress\`, `Common\` | The plugin's own logic. No game code, so it is unit tested. |
| `web\` | The viewer, the page that draws the pictures and the blueprint (`shots.html`), and three.js. |
| `tools\` | The launcher, the local viewer, the blueprint and website tools, and `Bench\` (below). |
| `SE2Core\` | Shared plugin code from Keen's prototype toolkit. Not edited here. |
| `docs\architecture.md` | How an export runs, the rules the code keeps, and recipes for common changes. **Read this before changing anything.** |
| `docs\designs\` | The original plan and research notes. They are history: the code and this file are current. |

After a game update, most fixes are in `Game\`.

`tools\Bench\` times an export without the game running, on ships built from the game's own models and textures, and
checks that two exports hold the same model. Its usage is at the top of `Program.cs`. Textures are decoded on the graphics
card where it can (any Direct3D 11 card), else on the processor; `SE2_NO_GPU=1` makes the benchmark use the processor.

## Licence

[MIT](LICENSE), for this project's own code. Code from others is listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Exported models contain Keen Software House's content and are not
covered.

Space Engineers 2 is a trademark of Keen Software House. This project is not affiliated with or endorsed by them.
