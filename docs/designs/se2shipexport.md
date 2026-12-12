# SE2ShipExport: export a ship as a 3D model (plan, 2026-12-06)

*   **Status:** the original plan, kept for its research notes on the game's model and armor data. Built and
    since extended well past it (glTF, lights, shots, blueprint, website folder): the README describes what
    the plugin does now.

## What the author wants

Export the 3D model of a ship built in game to a standard 3D file, for use in other tools (Blender, renders,
3D printing). The plugin reads the game's own model data; it never changes game files or saves.

## The smallest build that proves it

- Sit in a ship's cockpit (or look at it) and press **Shift+Minus** (rebindable, id `export`; see Decisions below).
- The plugin writes the ship to `Documents\SE2ShipExport\<ship name>_<time>.obj`, plus a `.mtl` with one
  colour per block colour.
- A notice in game confirms the export and gives the file name and the triangle count.
- One ship at a time, single player, highest detail level (LOD 0), no textures in the first version.

## What the research found (game 4.0.0.3169)

**No built-in exporter.** Nothing in the game writes OBJ, FBX or glTF. The game ships Assimp
(`Assimp64.dll`, `Silk.NET.Assimp.dll`), but only for its content pipeline's import and debug code,
unverified. So the plugin writes the file itself. OBJ is a few dozen lines of code; glTF (.glb) comes later.

**A ship has two kinds of geometry:**

1. **Blocks** (thrusters, cockpits, lights, functional blocks):
   - Each block entity has a `BlockModelComponent` (Game2.Simulation, `...CubeBlocks.Models`). Its definition
     holds the model, `ResourceHandle<ModelAsset>` (`ModelComponent.Model`). There are also damaged and
     build-stage models.
   - Its place in the grid is the block entity's `RelativeTransform` data (`Data.Get<RelativeTransform>()`,
     as `BlockRenderComponent.Init` reads it). The orientation is `CubeBlockComponent.BlockOrientation`,
     and the bounds are `AABB`.
   - Colour: `CubeBlockComponent.Color` (`ColorHSV?`).
   - On disk, models are `.vrm` files ("VRage Model, successor of MWM") under
     `GameData\Vanilla\Content\...\Models\` (1480 files). Block definitions refer to models by GUID
     (`"Model": "{G}8b0b4b88-..."`), not by path.
   - The game's own reader gives CPU-side arrays: `VRageBinaryModelReader.ReadLOD(n).ReadVertexData()`
     returns `VertexData` with public `Vector3[] Vertices`, `Byte4[] Normals`, `HalfVector2[] TexCoords` and
     `int[] TriangleIndices`. `ReadMeshData()` gives the parts and their materials.
2. **Armor** (the hull, all the armor cubes, slopes and corners):
   - It is not drawn per block. `BlockRenderComponent` explicitly skips armor.
   - The client meshes armor itself on the CPU. `ArmorRenderMesherComponent.GenerateSideRuntimeMeshes` takes
     `ArmorBlockSideMesh` LODs: `ImmutableArray<VertexFormatArmor>` (half-precision position, byte normal,
     half UV) plus `ImmutableArray<int>` indices.
   - One mesh per *block side*, kept in `_modelsByArmorBlockSide`. It is drawn instanced, per grid sector
     (`ArmorRenderComponent.ProcessGeometryAsync` → `ArmorSectorRenderData.InstancesPerModel`:
     `(RuntimeModel, SingleSided, Buffer<ArmorSideInstance>)`).
   - Hidden inner sides are already removed (`isRemovingInvisibleSides: true`), which is what an export
     wants.
   - Armor side meshes also ship as `.armside` / `.armblock` files.

**Other sources, rejected:**
- The physics collider's debug geometry has triangles, but only the simplified collision shape.
- Blueprints hold the block list in a container archive, but no geometry.

## Approach

All of it runs in game, on the client, from the plugin's key handler. Heavy work is spread over frames
with a budget, or done on a background thread from data copied on the engine thread.

1. **Collect** (engine thread, one frame):
   - The flown grid: the same lookup as SE2Camera, the observed entity or the local player's seat.
   - Per block: model handle, `RelativeTransform`, colour, name.
   - Armor: per sector, the side instances (side mesh + transform), copied from the render data the armor
     renderer already built.
2. **Load meshes** (background):
   - Each distinct model once: resolve the handle to its `.vrm`, read LOD 0 with the game's reader.
   - Each distinct armor side mesh once, from its CPU arrays.
3. **Write** (background):
   - Positions transformed into ship space (the ship's centre at the origin, its forward along -Z).
   - Normals and UVs, one OBJ group per block, materials by colour. Then the notice.

## Unknowns (spikes, in this order)

- **A1, handle to file:** how `ResourceHandle<ModelAsset>` resolves to a `.vrm` path or stream. Look at
  `ResourceHandle`, the asset manager, `ModelImporter.ImportData(FileHandle ...)` and `VRMAssetType`.
  Fallback: the asset's already-loaded data, if `ModelAsset` keeps CPU arrays.
- **A2, block placement:** does `RelativeTransform` place the model's origin correctly? The model's
  pivot may be offset (as with SE1's MWM). Check by exporting a few blocks and comparing them with the
  ship in game.
- **A3, armor instances:** where the per-sector `ArmorSideInstance` transforms can be read after the
  renderer has used them. `ArmorSectorRenderData` is pooled and freed. Either a postfix on
  `ArmorRenderComponent.ProcessGeometryAsync` / `ArmorRenderSector.Update` that copies the instances, or
  re-running `ArmorRenderSector.ProcessGeometry` on the grid's armor data.
- **A4, materials:** part materials from `MeshData` and textures (`.dds`?). These are for the version after
  the first. The first version only exports colour.

## Phases

- **A, spike:** a key that logs what it finds for the flown ship (block count, distinct models, one model
  resolved to a file, its vertex and triangle counts; armor sector and side counts), and writes a test OBJ of
  the non-armor blocks only. This proves A1 and A2.
- **B, armor:** the hull. Proves A3.
- **C, complete OBJ:** colours as materials, one group per block, options in a small JSON (LOD, whether to
  include interior blocks, scale).
- **D, glTF (.glb)** with textures, if wanted.

## Risks

- Model files are the game's content. Exported models are for personal use, and the README should say so.
- Big ships have thousands of blocks. Loading meshes and writing must stay off the engine thread, or be
  budgeted per frame.
- Half-precision armor positions are only exact enough relative to their side's local space. Transform in
  float after decoding.
- A game update can move these internals. Each source is its own feature, so a break turns off armor or blocks,
  not the plugin.

## Decisions and progress (2026-12-06)

**Author:** good starting plan. Use a key that every keyboard has, including reduced ones (no numpad).

**Key: Shift+Minus** (id `export`).
- First choice, Shift+U, was wrong: `ActionControlMapping.def` (one file for menu and gameplay, despite its
  `MainMenuData` folder) binds U to `ToggleUIVisibility`, and Shift+U changed the HUD in game.
- That file binds no `OemMinus`, `OemSemicolon` or `OemQuotes`. The minus key is on every keyboard, including
  reduced ones. Letters left unbound (I, N, O) are SE2Camera's.
- Code-side hard-coded keys aren't in that file: confirm Shift+Minus does nothing else in game.

**A1 solved (handle to file), from research:**
```
ResourceHandle h = blockModel.Model;                       // ResourceHandle<ModelAsset> converts implicitly
Singleton<FileSystem>.Instance.ContentCache.TryTranslateResourceHandle(h, out FileHandle file);
using Stream s = file.OpenRead();
var archive = new BinaryArchiveReader(s, file.Path, leaveStreamOpen: true);
var reader = new VRageBinaryModelReader(archive);
VertexData vd = reader.ReadLOD(0).ReadVertexData();          // Vertices, TexCoords, TriangleIndices
```

**A3 findings (armor), for phase B:**
- The client keeps no CPU list of visible sides. `ArmorRenderSector` drops its processed geometry after
  uploading it, and the side meshes are kept only as GPU `RuntimeModel`s.
- The persistent armor geometry is on the simulation side: `ArmorCollectorComponent._sectorData`
  (private, `Dictionary<Vector3I, SectorData>`, holding `ArmorSectorGeometryData` per sector).
- The public static `ArmorRenderSector.ProcessGeometry(ArmorSectorGeometryData, isRemovingInvisibleSides)`
  can re-run the visible-side pass on it.
- Each visible side is an `ArmorSideInstance` (private `_offset` Vector3I, `_rotation` IntegerOrientation,
  colour, material index) referring to a side mesh. The side mesh is an `ArmorBlockSide` resource, whose nodes
  hold LODs of `ArmorBlockSideMesh` (`Vertices` as `VertexFormatArmor`, `Indices`).
- The transform from side space to grid space happens in a shader. It has to be worked out from `_offset` /
  `_rotation` and checked in game.

**Built (phase A, not yet run in game):**
- Plain C#: `ShipModel.cs` (meshes and placements) and `ObjWriter.cs` (OBJ + MTL, one group per block,
  colours as materials, mirrored placements keep faces outward). 3 unit tests in `tests\`.
- `Game\`:
  - `Hooks.cs`: feature "Export ship (blocks)".
  - `ExportController.cs`: Shift+Minus polled from the client scene's tick; finds the flown grid; exports on a
    background thread.
  - `GridCollector.cs`: blocks, model file, `RelativeTransform`, colour. Armor is counted and skipped.
  - `ModelLoader.cs`: each distinct `.vrm` read once at LOD 0; normals left out until their packing is
    confirmed.
  - `Shortcut.cs`: Shift+key shortcuts, from SE2Camera.
- The scaffold's `PluginKeys.cs` was removed: `Shortcut` reads `keys.json` instead.

## Textures and paint: research (2026-12-06)

**Author:** the export only carries the paint colour. Functional blocks also have unpaintable textures, and
those should be included for the block details.

**Which material each part uses (all from the .vrm):**
- `ReadModelData().MaterialAssignments` (`Dictionary<MeshMaterialId, Guid>`) maps each part's material name
  to a material definition Guid.
- `ReadLOD(n).ReadMeshData().Parts[i]`: `Material` (MeshMaterialId) and `IndicesCount`. Part i's triangles
  start at the running sum of the earlier parts' `IndicesCount` (as the renderer's `LOD.ConvertPartsAndSections`
  does).
- Guid → `PBRMaterialDefinition` (Content\BlockMaterials\*.def), via
  `DefinitionManager.TryGetDefinition<T>(Guid, out T)`: to confirm in game.
- Its `ColorMetalTexture` / `NormalRoughnessTexture` / `ExtensionsTexture` are `ResourceHandle<TextureAsset>?`.
  They resolve to `.dds` files through the same `ContentCache.TryTranslateResourceHandle`: to confirm in game.

**Textures:**
- BC7 (DXGI 98, or 99 sRGB for `_cm`), up to 4096², with mipmaps. The game has no CPU decoder callable from C#.
- Channels (shaders under `VRage\GameData\Engine\Shaders`, DwarfStarPixel.hlsl):
  - `_cm`: rgb colour, a metalness.
  - `_nr`: xyz normal, w roughness.
  - `_add`: r AO, g emissive, b **paint mask**, a opacity (`clip(a - 0.5)`).

**Paint (Common/Color.hlsli `ColorizeGray`):**
- `CubeBlockComponent.Color` (ColorHSV, `Values` = H, S, V, A) is passed unchanged to the shader.
- Per pixel, the shader takes the texel's HSV and sets H and S to 0. It adds the paint (H = paint H,
  S = paint S, V = texel V + paint V, saturated), then blends towards that result by `mask × paint A`.
- So the paint is an offset applied to the texture, not a colour: the first export's `ToLinear()` colours were
  wrong.

## Phase B: armor (research and plan, 2026-12-06)

**Author:** looks really good now. Next: armor, with its colour and texture. After that, a better format for
websites and phones.

**Where the hull comes from:**
- Per grid sector, `ArmorCollectorComponent._sectorData[sector].GeometryData` (`ArmorSectorGeometryData`,
  block nodes). It's a private field, so it's read through `NeedField`.
- `ArmorRenderSector.ProcessGeometry(geometry, isRemovingInvisibleSides: true)` (public static) gives the
  visible sides. They're grouped by side mesh (`SideNodeId`: side resource + `NodePlace`). Each side has
  Offset (in half cells, 0.125 m), Rotation (`IntegerOrientation`), ColoringHSV, Skin and LockedUVs. The
  caller owns the buffers and must dispose them.
- Side mesh: `ArmorBlockSide.Load(FileHandle)` → `Nodes[NodePlace].LODs[0]` → `Vertices` (VertexFormatArmor:
  HalfVector4 position, Byte4 normal, HalfVector2 UV) and `Indices`.
- Placement (PBRArmorVertex.hlsl, Packing.hlsli `UnpackIntegerTransform`): row-vector matrix with rows
  `right = cross(up, -forward)`, `up`, `-forward`, then `offset × 0.125`. Directions in `Base6Directions`
  order: (0,0,-1), (0,0,1), (-1,0,0), (1,0,0), (0,1,0), (0,-1,0).

**How armor is textured:**
- Material: `skin.SideMaterials[side.SideMaterialVariant]`, else `skin.DefaultMaterial`. That is a
  `TilingArmorMaterialDefinition`: `MaterialInstances` (PBR parallax materials with cm/nr/add textures),
  `Tiles` (material index and transform per tile: NoTransform, Mirrored, Rotated, RotatedMirrored =
  (1,1), (-1,1), (-1,-1), (1,-1)), `TilesCount` (2×2) and `TileSize` (7×7).
- Sides with locked UVs use the mesh's UVs with the first material instance only.
- All other sides ignore the mesh UVs. The vertex shader projects UVs from the side's position in grid space
  (`ComputeUVs`: axis picked from the snapped normal), times `1/TileSize`, plus 8. The pixel shader moves
  every other row along by half a pattern (`1/VToURatio`). It then picks the tile from
  `floor(uv) mod TilesCount`, and mirrors or rotates the UV by the tile's transform.
- Paint: the same `ColorizeGray`, with the extensions blue-channel mask and the -0.55 V shift. The colour
  is per side, from `CubeBlockComponent.Color`, or silver when there is none.

**Plan:**
1. Engine thread: for each sector, run ProcessGeometry and copy every visible side to plain data (side
   mesh, matrix, paint, material, locked UVs), then dispose the buffers.
2. Background thread: load each distinct side mesh once (LOD 0). Place every side, and compute its UVs as
   the shader does, using the triangle's face normal (vertices are not shared between triangles).
3. Textures: per tiling material and paint, bake one seamless pattern texture covering a whole repeat
   period (TilesCount.x × lcm(TilesCount.y, 2) UV units). The shader's tile choice, row offset and
   mirroring are reproduced per pixel, so the exported UVs (projected UV ÷ period) repeat exactly like the
   game.
4. Sides with locked UVs: mesh UVs and the first material instance, baked like a functional block.
5. All armor goes in one OBJ group per material and paint ("Armor_..."), so the hull stays one object
   per look.

**Unknowns, checked in game by the log and preview:**
- Whether the grid in the client scene has `ArmorCollectorComponent` (it's a simulation type).
- That the side offsets and block placements share the same grid origin.
- That `PositionObjectSpace` in the armor shader is grid space, so the projected UVs line up across blocks.

## Clean armor (2026-12-06)

**Author:** armor looks great. The game's grime and panel lines are ugly in the export (expected). Make the
armor clean: keep the metallic look, lose the grime and the panel lines.

**What the light armor texture holds** (LightArmor_Standard_V1):
- `_cm` rgb: a flat mid grey (about 124) carrying the panel lines, grime, scratches and chips.
- `_cm` a: metalness, about 0.39; chips 1.0.
- `_add` b: paint mask, paintable everywhere except the chips.
- `_nr` a: roughness, about 0.38.

**Clean mode (the default; `ArmorBuilder.Build(clean: false)` keeps the tiled textures):**
- Per armor material, take the median of each channel over the majority kind of pixel (paintable, or bare where
  most of it is bare). Medians make thin lines and small chips drop out.
- Paint that pixel with the shader formula (PaintBaker) and write it as a 4×4 swatch PNG. A swatch is used
  instead of Kd, because image colours are sRGB in every viewer and Kd isn't.
- The median metalness and roughness go in the .mtl as `Pm` / `Pr` (the MTL PBR extension; Blender reads it).
- Locked and tiled sides look the same when clean, so they share one group per material and paint.

## Armor with lines (2026-12-06)

User feedback on clean armor: bring the panel lines back, with their normal maps, but still no grime.
Channel dumps of LightArmor_Standard_V1 showed where the lines live without grime: the displacement map
(R: grooves and rivets, nothing else), the normal map (bevels and rivets) and, less cleanly, the AO channel
(lines plus some scuffs). The colour texture carries lines, grime, scratches and chips together.

The "lines" look (the only armor look since the cleanup: the clean-only and full-texture styles were removed):
- colour = the clean median surface everywhere, painted with the game formula;
- lines shaded through the AO channel: typical AO x (1 - 0.6 x (1 - disp / typical disp)); without a
  displacement map, the AO channel clamped to its typical value;
- normal map composed with the same tile pattern; x / y negated on tiles mirrored along u / v; green flipped
  to OpenGL convention (glTF, three.js); one `<name>_normal.png` per material, written as `norm` in the .mtl;
- metalness / roughness stay the medians (Pm / Pr); locked-UV sides fall back to clean.
