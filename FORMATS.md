# BIT TOWN PS2 file formats

Covers Lethal Skies (LS1), Lethal Skies II (LS2) and Space War Attack (SWA). All values are little endian.
The layouts come from the game code: the LS1 and LS2 executables still contain their symbol tables, so function
names below are the originals. SWA is stripped; its formats were read from the data and checked against LS1/LS2.

Reference implementation: `source/Formats.cs`.

## Containers

**LS1 / LS2 `.dat`, `.pac`**: no magic.

| Offset | Type | Meaning |
|---|---|---|
| 0 | u32 | chunk count |
| 4 | count x (u32, u32) | offset, packed size |

Every chunk is compressed with LZ8. Usual order for an aircraft: meshes (RSX), texture (TIM), node tree (TOX),
collision (JUD), then in LS2 two more TIMs with alternative paint schemes.

**SWA `.DAT`**: magic `BTPK`, u32 count, then count x (name offset, name size, data offset, data size).
Names and data are compressed with LZX. A name unpacks to 128 bytes of text plus a u32 unpacked size.
The first entry is an `INFO` block (settings), followed by `.tox`, `.jud`, `.rsx` and `.tim` entries.

**`.grp`**: LZ8 streams of TIM++ images laid end to end, without a table.

## Compression

**LZ8** (`DualExpLz8`): flag byte, most significant bit first. 1 = literal byte.
0 = u16: distance `0x400 - (v & 0x3FF)`, length `(v >> 10) + 2`.

**LZX** (`expand`): same idea. The top two bits of the first byte select 10, 11 or 12 distance bits and only the
low six bits of that byte are flags. `0xFFFF` ends the stream.

## TIM and TIM++ textures

**TIM** is the PlayStation 1 layout with magic `10 00 00 10`: u32 flags (9 = 8 bit with palette), a palette block
(256 x RGB555), the image block, and an extra block with a 256 x RGBA32 palette. The viewer uses the RGBA palette.
Block header: u32 size, u16 x, y, w, h. `w` counts 16 bit units. The `y` of the palette block is the **palette slot**.

**TIM++** starts with an 0x80 byte header: `TM++`, u32 0, u32 mode (1 = 8 bit, 4 = 32 bit), u32 flags
(1 = palette, 2 = image), u32 x, y, slot, w, h, strip width, used w, used h. Then the RGBA32 palette and the
pixels, stored as vertical strips of `strip width` columns.

RGBA palettes are in GS order: swap bits 3 and 4 of the index. Alpha 0x80 is opaque.

**Binding to models.** Meshes carry a GS `TEX0` register. `(CBP - 0x3F80) / 4` is the palette slot and picks the
TIM. `TBP` is a position in video memory: areas of 1024 x 512 texels start at 0x1A40, 0x2240 and 0x2A40. The 256 byte
block number inside the area, un-swizzled with the PSMT8 block order, gives the top left texel, and `TW`/`TH` the size.

## RSX display lists (meshes)

| Offset | Type | Meaning |
|---|---|---|
| 0 | u24 | object count |
| 3 | u8 | version: 2, 3 in LS1; 4, 5 in LS2 and SWA |
| 4 | count x u32 | offsets, 0xFFFFFFFF = empty |

Each object is a DMA `ret` packet of VIF codes. A batch ends at `MSCAL`/`MSCNT`.

- `UNPACK V4-32` to address 0 with register descriptor `E`: GS registers (TEX0, ALPHA, TEST). There are one or
  three registers per loop.
- `UNPACK V4-32` to address 0 otherwise: the GIF tag of a triangle strip, with the vertex count in the low 15 bits.
  Batches without per-vertex colour store one colour in the quadword in front of the vertices.
- `UNPACK V3-32`: position, normal, colour (only when four quadwords are used per vertex), texture coordinate.
- `UNPACK V1-32`: colour alpha. On opaque surfaces this is a specular strength (GS HIGHLIGHT mode).
- `UNPACK V1-8`: strip flags. 1 = first vertex of a strip, 33 = first vertex with reversed winding.
- Unlit batches put everything in the first unpack: position, colour, texture coordinate with the flag in `w`.

Colours use 128 as 1.0. Space is right handed with +X right, +Y down, +Z forward.

## JUD collision meshes

Same offset table as RSX, and the same index as the visible mesh. u32 vertex count (padded to 16 bytes), bounding
sphere (4 floats), vertices (x, y, z, 1), then one u32 per triangle with three 9 bit indices at bits 5, 14 and 23,
ending with 0.

## TOX node trees and motion

`TOX2` (LS1), `TOX3` (LS2), `TOX4` (SWA). Section 0 describes the rest pose; further sections are recorded motions.

### TOX2 and TOX3

`TOX2`/`TOX3`, u8 section count at 4, u32 section offsets from 8. Section 0 is a command list; the top byte of a
word is the command, the low 24 bits are node index x 0xE0 (a plain index for 0x2F).

| Command | Data after the word |
|---|---|
| 00, 01 | parent, next, model word, [pivot], rotation, position |
| 02, 03 | parent, next, model word, [pivot], position, rotation, one pose, flags |
| 04, 05 | as 02, with two poses |
| 06, 07 | as 02, with flags and a value (mount points) |
| 08, 09 | as 04, plus a value (turret limits) |
| 0A, 0B | as 02, pose has position and rotation |
| 2F (LS2) | parent, next, model word, attributes, u16 code, u16 sub index, [pivot], [hinge frame], position, rotation, poses |
| 30 | per-frame rotation and position (supported by the code, not used by any file) |
| 40 | light: node, RGB, range x 100, kind, position (28 bytes) |
| 41 | effect point: node, kind, argument, position, vector (36 bytes) |
| 80 / 81 | end of frame / repeat |

Even numbers include the pivot, odd numbers leave it out. Model word: bits 0-14 mesh (0x7FFF = none), bits 15-29
mesh for the destroyed state (0x7FFF = unchanged, 0x3FFF = part disappears).
Attributes of 2F: bit 0 pivot, bit 1 hinge frame, bits 2-3 pose count, bit 4 poses include a position, bits 5+ type.

Motion sections are chained blocks: u32 node, u32 frame count, u32 has position, u32 more blocks follow; then per
frame [x, y, z] and three rotation angles. Values are **offsets from the rest pose**.

### TOX4

Magic, u32 version, u32 section count, u32 node count, u32 offsets from 0x10.

| Command byte | Contents |
|---|---|
| 00 | node: u8 type, s16 code, index, parent, next, mesh, destroyed mesh, u16 flags, position, rotation, optional data |
| 01 | light: u8 kind at +2, u32 node, position, range, RGB (28 bytes) |
| 02 | effect point: u8 kind at +1, u32 node, position, vector (32 bytes) |
| 03 | motion track: u8 flags (8 rotation, 16 position), u16 node, u32 frames, then absolute values |
| FE | name of a node: u16 index, u16 size, text (the original LightWave object name) |
| FF | end of section |

Node flags: 2 pivot, 4 hinge frame, 8 poses (u16 count, s16 first pose number), 16 poses include a position, bits 8+ sub index.

### Transform

```
R(r)  = Ry(r.y) * Rx(r.x) * Rz(r.z)
local = T(position) * R(hinge frame) * R(rotation)
draw  = world * T(pivot)
```

The pivot moves only the node's own mesh in LS1 and LS2. In SWA the children inherit it.

### Node types (LS2 and SWA numbers)

LS1 has flag bits instead of numbers. They were translated by matching the aircraft that appear in both games.

| Type | Meaning | Evidence |
|---|---|---|
| 1 | control surface | SWA names |
| 2, 3, 6, 7, 9 | swing wing, nozzle petal, gear door, missile bay door, landing gear | SWA names |
| 4 | canopy | position and movement |
| 8 | missile bay group | SWA names |
| 10-13 | pylons of different classes | SWA names (PL, PM, PR) |
| 18 | moving gate | SWA names |
| 22, 23 | weapon or turret, gun muzzle | SWA names |
| 25, 26 | wingtip vapour, afterburner flame | SWA names |
| 27 | texture group: sub index picks sheet 1-4 for everything below it. Map sheets are numbered `S01_1`, `S01_2`; enemies `AIRCV2`, `AIRCV3`; `HUGESHP1` and `2` are sheets 2 and 3. Other large enemies have a single sheet of their own name. | SWA names |
| 29 | lock-on point | LS2 code (`todLockOnObj`) and SWA names |
| 30 | VTOL nozzle | only on the AV-8B (four) and F-35 |
| 5, 19, 20, 24, 28, 31-39 | not identified; 31 and 32 occur only in cockpits, 37 moves the F-35 lift fan doors | |

Control surface code: 1 pitch, 2 yaw, 4 roll, 8 leading edge, 16 right side, 32 flap, 64 airbrake, 128 primary control.

## Terrain

40 x 40 tiles of 512 units, each a 9 x 9 grid of heights (negative is up) and a 64 x 64 texture. Rows run towards -Z.

| File | Contents |
|---|---|
| LS1 `MAPxx.rsx` | tiles of 5984 bytes: texture at 0x70, (normal, height) x 81 at 0x10E8; palette after the last tile |
| LS2 `.vty` | 81 floats per tile |
| LS2, SWA `.map` | RGBA32 palette (GS order), then 1600 textures |
| SWA `.HEI` | 84 floats per tile: 81 heights and 3 bounds |
| `MAP04`, `MAP12`, `MAP16.rsx` | explicit strips: (u, v, height), RGBA, (60 + grid index, strip flag); texture in `MAPxx.tim` |

The canyon maps set the GS `CLAMP` register to region repeat: `texel = (texel & mask) | base`, per tile.

Tile textures are PSMT8 data uploaded as PSMCT32 and have to be un-swizzled.

## Not decoded

- `CHIP.dat` (LS2): particle templates, no real geometry.
- `INFO` blocks (SWA): the bounding box and file names are known, the other settings are not.
- Cockpit instruments, HUD and interface layouts (`data/dual`), sound, movies and replays were not examined.
- The flyable world is larger than one 40 x 40 block: the game looks tiles up through a 256 x 256 table that also
  rotates them. The viewer shows the 40 x 40 block only.
