# BIT TOWN Model Viewer

Opens the models of Lethal Skies, Lethal Skies II and Space War Attack from the extracted game files and exports them
as FBX with their textures. Game files are only read, never changed.

`BitTownViewer.exe` is the whole program. Download it from the [Releases page](https://github.com/Megalith9/BitTownViewer/releases). It needs 64-bit Windows 10 or 11 and nothing else, and can be copied anywhere.

## Load

Use **Open files** or **Open folder**, or drop files and folders on the window. The last opened folder is loaded again
at the next start. If the program sits next to the game folders it finds them by itself.

| Kind | Files |
|---|---|
| Models | `.dat`, `.pac`, `.rsx` |
| Terrain | `.vty`, `.hei`, map `.rsx` |
| Images | `.tim`, `.grp` |

Many models take their texture from a `.tim` file next to them, so open them where they are instead of copying a single
`.dat` elsewhere. If a texture is missing or wrong, choose another image in the Textures tab; the export uses that choice.

## Export

- **Export FBX** (Ctrl+E) writes the open model.
- **Batch export** (Ctrl+B) writes the selected folder, or everything in the list.
- **File > Save textures as PNG** writes only the images.

Each export is one `.fbx` file plus a folder `<name>_textures` with PNG images. The textures are also stored inside the
FBX unless you switch that off. The file holds:

- one object per part, in the original hierarchy, with its origin on the hinge;
- normals, texture coordinates, materials and, where the game has them, vertex colours;
- every recorded motion, and one animation per group of moving parts (landing gear, flaps, canopy and so on).

The scale is 1 unit = 1 metre, Y up, nose towards +Z. The files were tested with Blender 4.5 and 5.0.

Command line:

```powershell
.\BitTownViewer.exe --export "model.dat" "model.fbx"
.\BitTownViewer.exe --batch "Lethal Skies II" "D:\Export"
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
- The game files store no animation speed. 30 frames per second is used.
- Parts shown as "Type 37" and similar are not identified.
- `CHIP.dat`, `OILDUMMY.dat` and `LINE04.dat` hold no usable geometry.

## Source

`source` holds the C# code and `build.ps1`, which needs the .NET SDK. `FORMATS.md` documents the file formats.
`source\python-version` is the earlier browser-based viewer. The program does not use it.

## License

The program and its source are under the [MIT license](LICENSE). This does not cover the games: models, textures and
other data exported from them still belong to their owners.
