"""Lays pictures side by side on white, three per row (transparent renders are put on white).

  python pistol_sheet.py <out.png> <picture> [picture ...]
"""
import math
import sys

from PIL import Image

TILE = 700


def main():
    out, paths = sys.argv[1], sys.argv[2:]
    tiles = []
    for p in paths:
        img = Image.open(p).convert("RGBA").resize((TILE, TILE))
        bg = Image.new("RGBA", img.size, (255, 255, 255, 255))
        bg.alpha_composite(img)
        tiles.append(bg)
    cols = min(3, len(tiles))
    sheet = Image.new("RGB", (TILE * cols, TILE * math.ceil(len(tiles) / cols)), (255, 255, 255))
    for i, t in enumerate(tiles):
        sheet.paste(t.convert("RGB"), (TILE * (i % cols), TILE * (i // cols)))
    sheet.save(out)


if __name__ == "__main__":
    main()
