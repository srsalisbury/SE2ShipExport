# Using the exported files

Each export goes into its own folder, `Documents\SE2ShipExport\<ship>_<date>_<time>\`:

| File | What it is | Use it for |
|---|---|---|
| `<ship>.glb` | The full ship as binary glTF 2.0: geometry, materials and textures in one file. | Websites on desktop, Blender, any glTF tool. |
| `<ship>_web.glb` | A lighter version: the game's lower-detail models and half-size textures (about a third of the size). | Phones and slow connections. |
| `<ship>.obj` + `<ship>.mtl` + `textures\` | Wavefront OBJ with the textures as PNG files. | Tools that don't read glTF, and 3D printing. |
| `web\` | Ready to upload: `index.html` (the studio viewer showing this ship), both .glb files, `three\` (three.js), `poster.jpg`, `embed.html`. | Putting this ship on a website as it is. |
| `shots\` | `studio_hero.png`, `poster.jpg`, `ortho_front/back/left/right/top.png` (transparent), `blueprint.png` (an engineering drawing: form and functional blocks, no paint or decals). | Galleries, thumbnails, social posts, a build sheet. |
| `<ship> viewer.html` | Made by `tools\viewer-latest.cmd`: the studio viewer with the ship embedded. | Looking at an export locally; not for a website (too big). |

**Looking at an export on your PC:** double-click `tools\viewer-latest.cmd`. `web\index.html` doesn't work
opened straight from disk (browsers block its scripts on `file://`); it works once uploaded, or served locally,
for example with `npx serve web`.

Use the .glb files for the web. The OBJ is much bigger (no instancing or compression) and loses the per-pixel
metalness, roughness and glow.

Model facts that apply to both formats:
- Units are metres; Y is up, and the ship faces +Z (glTF's "front"): the exporter turns it so the cockpit you
  sat in looks forward. Its left side is +X.
- Light blocks that are on glow in the colour you set in game, and the .glb carries each as a real light
  (`KHR_lights_punctual`: three.js, Blender and model-viewer read it). The brightness is a rough match.
- The model is centred on the ship's grid origin, not on its middle. Centre it in your scene: the bundled
  viewer and model-viewer do this for you.
- Paint is baked in. Light armor paint is partly metallic (about 0.4 metalness), as it is in the game.

## On a website

There are three ways to show a ship, from least to most work.

### 1. The bundled studio viewer (an iframe)

Simplest: upload the export's `web\` folder as it is (say to `/ships/MyShip/`) and paste the `<iframe>` from its
`embed.html`. It has everything it needs, three.js included (no CDN), and shows `poster.jpg` while the model
loads.

To serve several ships from one page instead, upload these files to the same folder on your site:
- `web\viewer.html` (next to the plugin)
- `<ship>.glb`
- `<ship>_web.glb`

Then embed the viewer:

```html
<iframe src="/ships/viewer.html?model=MyShip.glb"
        style="width:100%; aspect-ratio:16/9; border:0" loading="lazy" allowfullscreen></iframe>
```

The viewer gives you a slow turntable, studio lighting, a soft contact shadow, drag to orbit and pinch or scroll
to zoom. Phones load `<model name>_web.glb` automatically.

URL options:

| Option | Effect |
|---|---|
| `model=<file>.glb` | The ship to show (a path relative to `viewer.html`, or a full URL). |
| `web=<file>.glb` | The light file for phones, if it isn't named `<model>_web.glb`. |
| `lite` / `full` | Force the light or the full file. |
| `spin=0` | Start without the turntable. |
| `speed=<n>` | Turntable speed in turns per minute (default 2.5). |
| `bg=transparent` | No backdrop, so your page's background shows through. |
| `label=0` | Hide the ship name. |

One `viewer.html` can serve every ship: `viewer.html?model=MyShip.glb`, `viewer.html?model=MyOtherShip.glb`, and so on.
It loads three.js from the jsDelivr CDN. If your site has a strict Content-Security-Policy, allow
`cdn.jsdelivr.net` in `script-src`.

### 2. `<model-viewer>` (one tag, no code)

Google's [model-viewer](https://modelviewer.dev) web component reads these files as they are:

```html
<script type="module" src="https://cdn.jsdelivr.net/npm/@google/model-viewer@4/dist/model-viewer.min.js"></script>

<model-viewer id="ship" alt="My ship, built in Space Engineers 2"
              camera-controls auto-rotate auto-rotate-delay="2500" rotation-per-second="15deg"
              environment-image="neutral" exposure="1.1" shadow-intensity="1" tone-mapping="aces"
              loading="lazy" style="width:100%; height:auto; aspect-ratio:16/9; background:#1d2026">
</model-viewer>
<script>
  // Phones get the light file. Setting src here, not in the tag, means a phone never starts the full download.
  const phone = matchMedia('(pointer: coarse)').matches;
  document.getElementById('ship').src = phone ? '/ships/MyShip_web.glb' : '/ships/MyShip.glb';
</script>
```

Keep `environment-image="neutral"` (or another bright environment). The paint reflects its surroundings, so in
a dark environment it looks like tinted chrome instead of paint.

### 3. Your own three.js scene

Use this if the ship is part of a bigger scene or page. The files need nothing beyond `GLTFLoader`.
Quantised geometry (`KHR_mesh_quantization`) is built in, and there is no Draco or Meshopt to set up.

```js
import * as THREE from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';

const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: true });
renderer.setPixelRatio(Math.min(devicePixelRatio, 2));        // 3x screens cost a lot for little gain
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.toneMappingExposure = 1.1;
// outputColorSpace is sRGB by default in three.js r152+; set it if you are on an older version.

const scene = new THREE.Scene();
const pmrem = new THREE.PMREMGenerator(renderer);
scene.environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;   // bright surroundings for the paint

const phone = matchMedia('(pointer: coarse)').matches;
const gltf = await new GLTFLoader().loadAsync(phone ? 'MyShip_web.glb' : 'MyShip.glb');
const ship = gltf.scene;

// Centre the ship and scale it to a known size (the file is in metres, around the grid origin).
const box = new THREE.Box3().setFromObject(ship);
ship.position.sub(box.getCenter(new THREE.Vector3()));
const pivot = new THREE.Group();
pivot.add(ship);
pivot.scale.setScalar(4 / box.getSize(new THREE.Vector3()).length());
scene.add(pivot);
// Turntable: pivot.rotation.y += speed * dt in your render loop.
```

Things that matter:
- **Lighting.** Use an environment map, not only direct lights. Without one, metallic surfaces render black.
  The bundled `viewer.html` builds its own studio environment (soft boxes in a light grey room) if you want to
  copy it: see `studioEnvironment()` in that file.
- **Leave the materials alone.** Every material is double-sided, cut-out parts (grilles, decals) use alpha
  mask, and screens and lights have emissive maps. Raising a glowing material's `emissiveIntensity` to about
  1.5 makes screens read better on a bright page; the bundled viewer does this.
- **Shadows.** A soft contact shadow under the ship looks better than real-time shadow maps and costs less.
  three.js has an example (`webgl_shadow_contact`), and the bundled viewer has one too.
- **Freeing memory.** On pages where ships come and go, dispose of the old ship's geometries, materials and
  textures (`traverse` and call `.dispose()` on each).

### Hosting and performance

- **Size.** Expect a mid-size ship to be 15-25 MB full and 5-8 MB `_web`. Almost all of that is textures,
  already compressed as JPEG.
- **Server compression.** gzip or brotli saves about 10-20% on a .glb (the geometry part); JPEG images don't
  shrink further. Turn it on for `.glb` if your host lets you.
- **MIME type.** Serve `.glb` as `model/gltf-binary`. Most hosts already do; if the file downloads instead of
  loading, add that type.
- **Caching.** The files never change once exported, so cache them for a long time
  (`Cache-Control: public, max-age=31536000, immutable`). When you re-export a ship, give the new file a
  new name.
- **Cross-origin.** If the .glb is on another domain or a CDN, that server must send
  `Access-Control-Allow-Origin` for your site.
- **Lazy loading.** Don't download a ship until it is about to scroll into view: `loading="lazy"` on the
  iframe or model-viewer, or an `IntersectionObserver` in your own code.
- **Pause when off screen.** Browsers stop `requestAnimationFrame` loops in hidden tabs, but not when the canvas
  is scrolled out of view. In your own scene, stop the loop while an `IntersectionObserver` reports the canvas
  hidden; it saves phone batteries. The bundled viewer keeps rendering off screen, so on long pages put it
  low on the page with `loading="lazy"`.
- **Several ships on one page.** Each viewer is its own WebGL context, and browsers allow only about 8-16 at
  a time. For a gallery, show a still image for each ship and load the 3D viewer for one at a time.

## In Blender and other 3D tools

**Import the .glb if the tool can read it** (File > Import > glTF 2.0 in Blender). You get everything:
- the materials with their metal, roughness, normal and glow maps;
- smooth shading;
- repeated blocks as linked copies, so the file stays light.

**The OBJ** is for tools without glTF:
- Blender (File > Import > Wavefront .obj) reads the colour textures and the metalness and roughness
  values (`Pm` / `Pr`) from the .mtl.
- Normal maps are named in the .mtl as `norm`, which some tools ignore. To add one by hand, plug
  `<material>_normal.png` into a Normal Map node, set the image to Non-Color, and use OpenGL convention
  (green up).
- Each block is a separate object, and each armor type and paint is one object.
- Keep the `textures` folder next to the .obj and .mtl.

**3D printing.** Only the armor faces you can see are exported, so the hull is a shell, not a closed solid.
Before printing, close it up in your slicer or in Blender (for example, the 3D-Print Toolbox's "Make
Manifold"). Scale it down from metres to your print size.

## What the files don't contain

- Grime, scratches and chips on armor. Armor is your paint over the armor's clean finish, with its panel lines
  and rivets.
- Particles, thruster flames and anything else that isn't part of a block's model. (Lights that are on are
  included, as glTF lights.)
- Moving parts' motion. Rotors, pistons and thruster blades are posed as they were when you pressed the key.

## Before you publish

The models are built from Keen Software House's game content (block models and textures). Check Keen's
terms for fan content before putting them on a public site.
