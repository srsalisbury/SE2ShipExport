# How the plugin works

For people who want to change the code. What the plugin does for players is in the [README](../README.md).

## One export, from key to files

```text
 client scene thread            export thread                          worker pool        picture thread
 (the game's, every frame)      (ours, Game\ExportQueue)               (1 to 8 threads)   (Game\PictureQueue)

 ExportController: key pressed
 ShipSnapshot, ArmorCapture
 ShipCopy: 3 ms per frame  -->  ExportPipeline
                                  ModelLoader        .vrm files
                                  MaterialBuilder    .dds files   -->  decode, paint, PNG, JPEG
                                  ArmorBuilder       .armside     -->  patterns, merging
                                  TextureDedupe
                                  ObjWriter                       -->  text
                                  GlbWriter (twice)               -->  packed meshes
                                  SavedExport  ------------------------------------------->  ShotRenderer
                                  next ship                                                  WebPackage
```

Everything between reading the game and writing files goes through one plain data type, `ShipModel`
([Model/ShipModel.cs](../Model/ShipModel.cs)): meshes, where each copy of them goes, materials, textures and lights.
The readers fill it, the writers only read it.

## Folders

| Folder | Job | Start with |
| --- | --- | --- |
| `Game\` | Everything that touches the game: hooks, reading blocks, models, armor and materials, the export's steps, the on-screen cards | `Hooks.cs`, `ExportController.cs`, `ExportPipeline.cs` |
| `Model\` | The ship as plain data | `ShipModel.cs` |
| `Textures\` | Game textures (DDS) to paint, PNG and JPEG | `MaterialBuilder.cs`, `TextureStore.cs` |
| `Armor\` | The hull: geometry and the tile pattern, as the game's shaders draw them | `ArmorBuilder.cs` |
| `Writers\` | OBJ and glTF files | `ObjWriter.cs`, `GltfScene.cs` |
| `Pictures\` | Shots, blueprint and website folder, with a hidden browser | `ShotRenderer.cs` |
| `Progress\` | State and timing of the cards and the key hint; drawing them is in `Game\` | `ExportProgress.cs` |
| `Common\` | The worker pool and file names | `WorkerPool.cs` |
| `SE2Core\` | Keen's shared plugin code. Not edited here | |

## Rules that hold everywhere

- **Only `Game\` may use `Keen.*`**, besides the entry point `ShipExportPlugin.cs`. The build fails otherwise. Everything
  else is plain C#, so it has unit tests and a game update can't break it.
- **The game's objects are read on the client scene thread only**, within 3 ms per frame. What leaves that thread is
  copied (`ShipSnapshot`) or pinned (`ArmorCapture`).
- **The game's files are read on the export thread only.** The game's readers need memory that `ExportQueue` sets up for
  that thread. Pool jobs get plain data.
- **A pool job must not wait for other pool jobs**, or the pool can lock up. `WorkerPool.Inline` runs jobs at once, and
  is what the builders and writers use when they are given no pool (most tests).
- **Exports are deterministic.** The same ship gives the same bytes, with any number of threads. `Bench compare` and the
  hash check below depend on it.
- **Only models, textures and the OBJ are essential.** Everything else goes through `OptionalStep`: a failure is a warning
  on the card, and the rest still gets written.
- **Every hook and private game member is declared in `Hooks.cs`.** If a game update removes one, only the feature that
  needs it switches off.

## Conventions worth knowing

- The game and System.Numerics use row vectors: `v' = v * M`, so `local * parent` reads from left to right.
- The game's triangles are clockwise; OBJ and glTF are counter-clockwise. Each writer swaps two corners.
- `Paint` holds the game's raw `ColorHSV`: hue and saturation replace, value is an offset (`PaintBaker`).
- What each channel of a game texture holds is named in `GameTextureChannels.cs`.
- Names in `Game\` with an `N` prefix (`NVector3`) are System.Numerics types, where the game has its own.

## Recipes

**Add a file format.** Write a class in `Writers\` that takes a `ShipModel` and a path. Add a value to `ExportStep`
and its name and weight to `ExportProgress.Steps` (both in `Progress\ExportProgress.cs`), and a call in
`ExportPipeline.Run`, through `OptionalStep` unless the export is worthless without it. `tools\Bench\ExportTimer.cs` lists the
writers too: add it there to time it.

**Add a texture to materials.** Read it in `Game\MaterialSource.cs` into `MaterialTextures`, decode it in
`DecodedMaterial`, store it from `MaterialBuilder` with `TextureStore.Add`, and give `ObjMaterial` a property with the
path. Add it to `ObjMaterial.TextureSlots`, or materials that differ only in it get merged. Then use it in
`GltfScene.MaterialIndex` and `ObjWriter.WriteMaterials`. A setting that is not a texture goes into the `look` text in
`TextureDedupe` instead.

**Export something new from the game.** Find it with Keen's toolkit, declare the members in `Hooks.cs` as a feature of its
own, read it in `BlockReader` into `ShipBlock`, and turn it into plain data in `ModelLoader`.

**Change how fast or how good.** The limits are constants at the top of the class that uses them: the time per frame in
`ExportController`, texture sizes in `TextureLimits`, JPEG quality in `TextureStore`, thread count in `WorkerPool`.

## Check a change

```powershell
dotnet test tests                                                                  # seconds
dotnet run --project tools\Bench -c Release -- "<Game2 folder>" C:\temp\old small  # before the change
dotnet run --project tools\Bench -c Release -- "<Game2 folder>" C:\temp\new small  # after it
dotnet run --project tools\Bench -c Release -- compare C:\temp\old\small_0 C:\temp\new\small_0
```

`Bench` builds a ship from the installed game's own files, without starting the game, and prints how long each step took.
`compare` says whether two exports hold the same model. For a change that should alter nothing, the files must be the same
byte for byte:

```powershell
Get-ChildItem C:\temp\old\small_0 -Recurse -File | Get-FileHash | Select-Object -ExpandProperty Hash > C:\temp\old.txt
```

Neither covers `Game\`: try an export in the game after changing it.
