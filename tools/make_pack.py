#!/usr/bin/env python3
"""Build the HD interface pack from the client's own extracted images.

For each interface image listed in ui_texture_ids.txt:
  1. colour is bled into fully transparent pixels, so smoothing never pulls in black edges;
  2. colour and transparency are each upscaled 4x with the xBR pixel-art filter (ffmpeg);
  3. the result is reduced to the pack scale (2x by default) with Lanczos and sharpened a little
     (unsharp mask: colour, and more gently the outline);
  4. colour is bled into transparent pixels again and the image is saved as <id>.png.
The same steps (with a plain average for the reduction) run in the client add-on for images the
pack does not cover, so both kinds of image look the same.

The pack holds no game files of its own: it is made on the player's machine from the images
the client has already extracted from its DAT files.

Usage:
  python3 make_pack.py --src <extracted>/textures --out <pack folder> [--scale 2] [--jobs 8]
Needs Python 3.9+, Pillow, numpy and ffmpeg (with the xbr filter) on the PATH.
"""
import argparse
import os
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import numpy as np
from PIL import Image

HERE = Path(__file__).resolve().parent
# The client flips these images' rows after loading them (AcUiPanel.s_UpsideDownIcons), so the
# HD copies are stored flipped the same way.
FLIPPED = {f"0x0600{n:04X}" for n in range(0x3007, 0x3012)}


def bleed(rgba: np.ndarray, rounds: int = 16) -> np.ndarray:
    """Give fully transparent pixels the average colour of their nearest visible neighbours."""
    out = rgba.astype(np.float32)
    known = out[..., 3] > 0
    if known.all() or not known.any():
        return rgba
    for _ in range(rounds):
        if known.all():
            break
        acc = np.zeros(out.shape[:2] + (3,), np.float32)
        cnt = np.zeros(out.shape[:2], np.float32)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                if dx == 0 and dy == 0:
                    continue
                k = np.roll(np.roll(known, dy, 0), dx, 1)
                c = np.roll(np.roll(out[..., :3], dy, 0), dx, 1)
                acc += c * k[..., None]
                cnt += k
        grow = (~known) & (cnt > 0)
        out[grow, :3] = acc[grow] / cnt[grow][:, None]
        known = known | grow
    return np.clip(out + 0.5, 0, 255).astype(np.uint8)


SHARPEN = 1.0        # colour, matches AcUiHdScale.Sharpen
SHARPEN_EDGES = 0.5   # transparency, matches AcUiHdScale.SharpenEdges


def unsharp(chan: np.ndarray, amount: float) -> np.ndarray:
    """Move each value away from the 3x3 (1 2 1 / 2 4 2 / 1 2 1) blur of its neighbourhood."""
    if amount <= 0:
        return chan
    v = chan.astype(np.float32)
    p = np.pad(v, [(1, 1), (1, 1)] + [(0, 0)] * (v.ndim - 2), mode="edge")
    blur = (p[:-2, :-2] + 2 * p[:-2, 1:-1] + p[:-2, 2:] + 2 * p[1:-1, :-2] + 4 * p[1:-1, 1:-1]
            + 2 * p[1:-1, 2:] + p[2:, :-2] + 2 * p[2:, 1:-1] + p[2:, 2:]) / 16
    return np.clip(np.floor(v + amount * (v - blur) + 0.5), 0, 255).astype(np.uint8)


def xbr4(img: Image.Image, tmp: Path) -> Image.Image:
    src, dst = tmp / "in.png", tmp / "out.png"
    img.save(src)
    subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-i", str(src), "-vf", "xbr=n=4",
                    "-pix_fmt", "rgb24", str(dst)], check=True, stdin=subprocess.DEVNULL)
    return Image.open(dst).convert("RGB")


def build_one(image_id: str, src_dir: Path, out_dir: Path, scale: int) -> str:
    src = src_dir / f"{image_id}.png"
    if not src.exists():
        return "missing"
    orig = Image.open(src).convert("RGBA")
    w, h = orig.size
    with tempfile.TemporaryDirectory() as td:
        tmp = Path(td)
        rgba = bleed(np.asarray(orig))
        colour = xbr4(Image.fromarray(rgba[..., :3]), tmp)
        alpha_vals = rgba[..., 3]
        if alpha_vals.min() == 255:
            alpha = Image.new("L", colour.size, 255)
        else:
            alpha = xbr4(Image.fromarray(alpha_vals).convert("RGB"), tmp).convert("L")
    size = (w * scale, h * scale)
    if scale != 4:
        colour = colour.resize(size, Image.LANCZOS)
        alpha = alpha.resize(size, Image.LANCZOS)
    rgb = unsharp(np.asarray(colour), SHARPEN)
    a = np.asarray(alpha)
    if a.min() < 255:
        a = unsharp(a, SHARPEN_EDGES)
    out = bleed(np.dstack([rgb, a]))
    img = Image.fromarray(out, "RGBA")
    if image_id in FLIPPED:
        img = img.transpose(Image.FLIP_TOP_BOTTOM)
    img.save(out_dir / f"{image_id}.png", optimize=True)
    return "ok"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--src", required=True, help="the client's extracted/textures folder")
    ap.add_argument("--out", required=True, help="folder to write the pack to")
    ap.add_argument("--ids", default=str(HERE / "ui_texture_ids.txt"), help="list of image ids")
    ap.add_argument("--scale", type=int, default=2, choices=(2, 3, 4), help="pack scale (default 2)")
    ap.add_argument("--jobs", type=int, default=os.cpu_count() or 4)
    ap.add_argument("--force", action="store_true", help="rebuild images that already exist")
    a = ap.parse_args()
    src, out = Path(a.src).expanduser(), Path(a.out).expanduser()
    out.mkdir(parents=True, exist_ok=True)
    ids = [x.strip() for x in Path(a.ids).read_text().split() if x.strip()]
    todo = [i for i in ids if a.force or not (out / f"{i}.png").exists()]
    done = {"ok": 0, "missing": 0, "failed": 0}

    def job(i):
        try:
            return build_one(i, src, out, a.scale)
        except Exception as e:  # keep going; report at the end
            print(f"{i}: {e}", file=sys.stderr)
            return "failed"

    with ThreadPoolExecutor(a.jobs) as ex:
        for n, r in enumerate(ex.map(job, todo), 1):
            done[r] += 1
            if n % 50 == 0 or n == len(todo):
                print(f"{n}/{len(todo)}", flush=True)
    (out / "pack.txt").write_text(f"scale {a.scale}\nimages {len(ids)}\n")
    print(f"built {done['ok']}, missing in source {done['missing']}, failed {done['failed']}, "
          f"already there {len(ids) - len(todo)}")
    return 1 if done["failed"] else 0


if __name__ == "__main__":
    sys.exit(main())
