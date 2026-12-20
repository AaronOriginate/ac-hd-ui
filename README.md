# HD interface pack for the Unity AC client

The classic interface art is small pixel art. At Interface Sizes like 150%, 175% or 200% the client
scales it up with hard pixel edges, which looks blocky and is tiring to read. This project gives the
client smooth HD copies of the interface images without changing any layout.

## What it does

- **Pack:** an HD copy of each of the 850 interface images (frames, panels, buttons, tabs, meters,
  toolbar art), made from the client's own extracted images. Each image is upscaled 4x with the
  xBR pixel-art filter, colour and transparency separately, reduced to 2x and sharpened a little.
- **Client add-on:** `AcUiHd.cs`. The client keeps loading and laying out the original images; at
  draw time each one is swapped for its HD copy, drawn into the same rectangle with smooth filtering.
  Sizes, tiling and hit areas come from the originals, so nothing moves or changes size.
- **Smoothing on draw:** `AcUiHdScale.cs`. Images with no pack file (item icons, spell icons, the
  toolbar orbs and other icons the client composes at run time) are smoothed the same way the first
  time they are drawn, so every icon and interface image is covered. Only fonts and the mouse
  pointer stay as they are.

## Folders

| Folder | Contents |
|---|---|
| `client/AcUiHd.cs` | The add-on (UnityEngine only) |
| `client/AcUiHdScale.cs` | The smoothing filter used on draw (plain C#) |
| `client/INTEGRATION.md` | The three hooks to add in the client, and what was tested |
| `tools/make_pack.py` | Builds the pack from the client's `extracted/textures` |
| `tools/ui_texture_ids.txt` | The 850 interface image ids |

## Build the pack

Needs Python 3.9+, Pillow, numpy and ffmpeg.

```
python3 tools/make_pack.py --src "<client data>/extracted/textures" --out "<client data>/ui-hd"
```

`<client data>` is the client's `Application.persistentDataPath` (the folder that holds `extracted`).
The pack is about 37 MB at 2x. Use `--scale 3` or `--scale 4` for larger copies.

## Game art

This repository holds no game files and no images. The pack is built on the player's machine from
the images the client has already extracted from its own DAT files.

## Licence

MIT for the code in this repository. See `LICENSE`.
