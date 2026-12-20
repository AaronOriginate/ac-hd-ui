# Client changes

Three small changes in the Unity client, plus two new files. Line positions are described by method,
not line number, so they survive edits.

## 1. Add the add-on

Copy `AcUiHd.cs` and `AcUiHdScale.cs` into the client's scripts (anywhere in the same assembly as
`AcUiPanel` and `AcGuiBatch`). `AcUiHd.cs` needs only UnityEngine; `AcUiHdScale.cs` is plain C#.

## 2. Tag each interface image with its id

In `AcUiPanel.Tex(string id)`, where the freshly loaded texture is stored in the cache:

```csharp
s_TexCache[id] = AcUiHd.Attach(texture2D, id);
```

`Attach` only records `texture instance -> id` and returns the texture unchanged. Cached returns
need nothing, they were tagged on their first load.

## 3. Swap at draw time

At the top of these three `AcGuiBatch` methods (the other `DrawTexture` overloads call them):

```csharp
// DrawTexture(Rect position, Texture image, ScaleMode scaleMode, bool alphaBlend, float imageAspect)
// DrawTexture(Rect position, Texture image, ScaleMode scaleMode, bool alphaBlend, float imageAspect,
//             Color color, float borderWidth, float borderRadius)
image = AcUiHd.ForDraw(image);

// DrawTextureWithTexCoords(Rect position, Texture image, Rect texCoords, bool alphaBlend)
image = AcUiHd.ForDraw(image, texCoords);
```

Put the line before the `Rec` recording call so snapshots record what was really drawn.

## Why this is safe

- Every size calculation still sees the original texture: `Tiled`, `TiledBoth`, `TiledV`, `Native`,
  `DrawNativeClipped`, `DrawBar`, `TileH`/`TileV`, the toolbar `OrbCut`, `ItemIcon` and the rest all
  run before the draw call and use the original `width`/`height` and pixels.
- The draw itself uses normalised texture coordinates, so the HD copy lands in exactly the same
  rectangle with exactly the same crop or tiling.
- Coordinates outside 0..1 (tiling) get a Repeat copy; everything else gets a Clamp copy, so smooth
  filtering never bleeds the opposite edge into a border.
- HD copies use trilinear filtering with mipmaps and a mip bias of -0.5 (`AcUiHd.MipBias`), so they
  stay sharp at 150% and still look right at 75% and 100%.
- The batcher's atlas only takes point-filtered textures, so HD copies are drawn on their own
  (`Quad` takes the smooth path). Expect a few more draw calls, no layout change.
- Images with no pack file are smoothed on their first draw instead (see below), from the very
  pixels the client built, so composed icons keep their effect patterns and plates.

## Where the HD copies come from

1. **The pack**, for images the client loads by id (frames, panels, buttons, tabs, meters).
2. **Smoothing on draw** (`AcUiHdScale`), for every other point-filtered, readable image up to
   128 pixels a side: item icons with their underlays and effect patterns (`ItemIcon`), spell icons
   (`AcSpellIcon.Build`), spell component icons, the toolbar orb cut-outs (`OrbCut`, `GreyOrb`),
   and any icon the pack does not list. It runs the same steps as the pack builder (bleed, xBR-style
   4x, average down to 2x, unsharp mask) on the texture's own pixels, about 1-2 ms for a 32 x 32 icon, at most
   3 ms a frame; anything past that is drawn as it is for a frame and smoothed on the next.
   If the original texture is changed later (`Texture.updateCount` moves), the copy is remade;
   a texture that keeps changing is left alone after three remakes. Copies of textures the client
   destroys are freed every 600 frames.

## The pack

`tools/make_pack.py` builds `<id>.png` for every id in `tools/ui_texture_ids.txt` (850 interface
images: every `0x06` image named in the UI layouts plus those the client code names directly) from
the player's own `extracted/textures`. It takes a minute or two and makes about 37 MB at 2x.

By default `AcUiHd` reads `<persistentDataPath>/ui-hd`. A natural place to build it is the first-run
extraction (one more stage after `ui-textures`), or the pack can ship with the client.

Settings:

| Setting | Effect |
|---|---|
| `AcUiHd.On` | Turn the swap on or off at runtime (call `AcUiHd.Clear()` after changing the pack) |
| `AC_UI_HD=0` | Start with it off |
| `AC_UI_HD_DIR` | Read the pack from another folder |
| `AC_UI_HD_SMOOTH=0` | No smoothing on draw: pack images only |
| `AC_UI_HD_SMOOTH_MAX` | Largest side, in pixels, of an image smoothed on draw (default 128) |
| `AC_UI_HD_LOG=1` | List ids drawn with no HD copy at all in `ui-hd/missing.txt` |

`AcUiHd.Stats()` returns a one-line status (pack images, smoothed images, memory) for a debug
command.

## Still pixel art

- Fonts (the glyph atlas has its own path, and the atlases are bigger than the smoothing limit).
- The mouse pointer (a hardware cursor, not drawn by the batcher).
- Bilinear textures built in code (they are already smooth), and images over 128 pixels a side
  that the pack does not list.

## Tested

The same hooks were added to a local copy of the client (by patching its compiled assembly, so
the change is exactly the one described here) and run against the live game at 150% and 200%:

- The toolbar, chat, vitals, radar and item bar kept the same size and position as the original.
- The round toolbar buttons (built by `OrbCut` from the original pixels) still drew.
- Hovering the toolbar buttons, chat tabs and Send button changed no sizes.
- No errors in the log.

A second run added smoothing on draw, at 150% and 200%, with the inventory, spell components and
spellbook open:

- Item icons in the pack grid and equipment slots, with their underlays, drew smooth at the same
  size; stack counts (font) unchanged.
- The toolbar orb cut-outs drew smooth.
- Hovering an item changed no sizes. No errors in the log and no ids in `missing.txt`.

Spell icons take the same path but the test character had none on screen. The character sheet,
vendor and chess windows were not opened.
