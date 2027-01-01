# BIT TOWN Model Viewer

A vibecoded tool that opens the models of Lethal Skies, Lethal Skies II and Space War Attack from the PS2 disc images or the
extracted game files and exports them as FBX with their textures.

## Load

Use **Open files** or **Open folder**, or drop disc images, files and folders on the window.

Disc images are read directly, nothing has to be extracted. Opening a folder also finds the images of the three games
in it.

| Kind | Files |
|---|---|
| PS2 discs | `.iso`, `.bin` with or without `.cue` (not compressed: no `.chd`, `.cso`) |
| Models | `.dat`, `.pac`, `.rsx` |
| Terrain | `.vty`, `.hei`, map `.rsx` |
| Images | `.tim`, `.grp` |

Many models take their texture from a `.tim` file next to them, so open them where they are instead of copying a single
`.dat` elsewhere. If a texture is missing or wrong, you can choose another image in the Textures tab.

## Export

- **Export FBX** (Ctrl+E) writes the open model.
- **Batch export** (Ctrl+B) writes the selected folder, or everything in the list.
- **File > Save textures as PNG** writes only the images.

Each export is one `.fbx` file plus a folder `<name>_textures` with PNG images. The textures are also stored inside the
FBX unless you switch that off. The file holds:

- One object per part, in the original hierarchy, with its origin on the hinge.
- Normals, texture coordinates, materials and, where the game has them, vertex colours.
- Every recorded motion, and one animation per group of moving parts (landing gear, flaps, canopy, etc).

The scale is 1 unit = 1 metre, Y up, nose towards +Z. The files were tested with Blender 4.5 and 5.0.

Command line:

```powershell
.\BitTownViewer.exe --export "model.dat" "model.fbx"
.\BitTownViewer.exe --batch "Lethal Skies II" "D:\Export"
.\BitTownViewer.exe --batch "Lethal Skies II.iso" "D:\Export"
.\BitTownViewer.exe --export "Lethal Skies II.iso\DATA\BIT\AIRCRAFT\model.dat" "model.fbx"
```

## View

| Action | Control |
|---|---|
| Turn / move / zoom | drag / right drag or Shift+drag / wheel |
| Select a part | click it |
| Fit in the view | F2 |
| Play or pause a motion | Space |

## Known limits

- Lighting in the 3D view is an approximation, and environment reflections are not drawn or exported.
- The game files store no animation speed so 30 FPS is used.
- Parts shown as "Type 37" and similar are not identified.
- `CHIP.dat`, `OILDUMMY.dat` and `LINE04.dat` hold no usable geometry.

## Source

`source` holds the C# code and `build.ps1`, which needs the .NET SDK. `FORMATS.md` documents the file formats.

## License

The program and its source are under the [MIT license](LICENSE). This does not cover the games: models, textures and
other data exported from them still belong to their owners.
