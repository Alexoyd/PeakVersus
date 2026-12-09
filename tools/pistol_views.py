"""Left / back / right views of a pistol reference with Qwen-Image-Edit, for the multi-view texture (texturer_3d.py).
Same prompts as D:\\IA\\production\\objets_refaits.py (ANGLES), adapted to a game item render.
Usage: python pistol_views.py <work_dir> <id> [<id> ...]   (reads refs/<id>.png, writes vues/<id>_<view>.png)
"""
import shutil
import sys
from pathlib import Path

from pistol_style_refs import COMFY_IN, edit, ensure_comfy, free, run

STYLE = "Same game item render style and lighting, pure white background, no shadow, no text."
ANGLES = {
    "gauche": "Show the exact same object seen from its left side, strict side view, same size and proportions, same colours and materials. " + STYLE,
    "dos": "Show the exact same object seen from behind, strict back view, same size and proportions, same colours and materials. " + STYLE,
    "droite": "Show the exact same object seen from its right side, strict side view, same size and proportions, same colours and materials. " + STYLE,
}

if __name__ == "__main__":
    work = Path(sys.argv[1])
    (work / "vues").mkdir(parents=True, exist_ok=True)
    ensure_comfy(work)
    for mid in sys.argv[2:]:
        name = f"peakversus_{mid}.png"
        shutil.copy(work / "refs" / f"{mid}.png", COMFY_IN / name)
        for view, text in ANGLES.items():
            target = work / "vues" / f"{mid}_{view}.png"
            if target.exists():
                continue
            files = run(edit(name, text, f"peak_versus/{mid}_{view}", seed=7), f"{mid} {view}")
            if files:
                shutil.copy(files[0], target)
    free()
    print("views done")
