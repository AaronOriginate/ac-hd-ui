# Client changes

Three small changes in the Unity client, plus one new file. Line positions are described by method,
not line number, so they survive edits.

## 1. Add the add-on

Copy `AcUiHd.cs` into the client's scripts (anywhere in the same assembly as `AcUiPanel` and
`AcGuiBatch`). It has no dependencies beyond UnityEngine.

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
- HD copies use trilinear filtering with mipmaps, so they also look right at 75% and 100%.
- The batcher's atlas only takes point-filtered textures, so HD copies are drawn on their own
  (`Quad` takes the smooth path). Expect a few more draw calls, no layout change.
- Images the pack lacks, and textures built in code (orb cut-outs, composed item icons), are drawn
  as now.

## The pack

`tools/make_pack.py` builds `<id>.png` for every id in `tools/ui_texture_ids.txt` (850 interface
images: every `0x06` image named in the UI layouts plus those the client code names directly) from
the player's own `extracted/textures`. It takes a few minutes and makes about 32 MB at 2x.

By default `AcUiHd` reads `<persistentDataPath>/ui-hd`. A natural place to build it is the first-run
extraction (one more stage after `ui-textures`), or the pack can ship with the client.

Settings:

| Setting | Effect |
|---|---|
| `AcUiHd.On` | Turn the swap on or off at runtime (call `AcUiHd.Clear()` after changing the pack) |
| `AC_UI_HD=0` | Start with it off |
| `AC_UI_HD_DIR` | Read the pack from another folder |
| `AC_UI_HD_LOG=1` | List ids drawn without an HD copy in `ui-hd/missing.txt` |

`AcUiHd.Stats()` returns a one-line status (images loaded, memory) for a debug command.

## Still pixel art

- Fonts (the glyph atlas has its own path).
- Images the client builds from pixels at runtime: the toolbar orb cut-outs and composed item icons.
  These could use the same idea later by building an HD twin from the HD source.
- Item icons in `extracted/icons` are not in the pack yet.

## Tested

The same hooks were added to a local copy of the client (by patching its compiled assembly, so
the change is exactly the one described here) and run against the live game at 150% and 200%:

- The toolbar, chat, vitals, radar and item bar kept the same size and position as the original.
- The round toolbar buttons (built by `OrbCut` from the original pixels) still drew.
- Hovering the toolbar buttons, chat tabs and Send button changed no sizes.
- No errors in the log.

Other windows (spellbook, character sheet, vendor, chess) were not opened in that test.
