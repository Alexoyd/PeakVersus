"""Reference images of the PEAK Versus prank pistol for the local image-to-3D chain (TripoSG + texturer_3d.py).

Renders the procedural model (pistol_model.py) orthographically, camera level (no pitch), on white, like the
texturer expects: the reference at a three-quarter angle, and the left / back / right views at +90 / +180 / +270.
Usage: python pistol_refs.py <work_dir>   (writes refs/pistolet.png and vues/pistolet_<gauche|dos|droite>.png)
"""
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

from pistol_model import MATERIALS, build, rot_x, rot_y

REFERENCE_YAW = 130


def render(mesh, path, yaw, size=1024, supersample=2):
    big = size * supersample
    verts = np.array(mesh.vertices)
    normals = np.array(mesh.normals)
    rotation = rot_x(0) @ rot_y(yaw)
    view = (verts - verts.mean(axis=0)) @ rotation.T
    scale = big * 0.72 / max(np.ptp(view[:, 0]), np.ptp(view[:, 1]))
    light = np.array([-0.45, 0.7, -0.55])
    light /= np.linalg.norm(light)
    polys = []
    for material, corners in mesh.faces:
        idx = [v for v, _ in corners]
        # Per-vertex normals averaged: softer than flat facets, closer to a finished asset.
        n = np.mean([normals[k] for _, k in corners], axis=0) @ rotation.T
        n /= max(np.linalg.norm(n), 1e-9)
        if n[2] > 0.05:
            continue
        shade = 0.55 + 0.45 * max(0.0, float(np.dot(n, light)))
        color = tuple(int(255 * min(1.0, c * shade)) for c in MATERIALS[material])
        pts = [(big / 2 + view[i, 0] * scale, big / 2 - view[i, 1] * scale) for i in idx]
        polys.append((np.mean(view[idx, 2]), pts, color))
    image = Image.new("RGB", (big, big), (255, 255, 255))
    draw = ImageDraw.Draw(image)
    for _, pts, color in sorted(polys, key=lambda p: -p[0]):
        draw.polygon(pts, fill=color, outline=color)
    image = image.filter(ImageFilter.GaussianBlur(0.6)).resize((size, size), Image.LANCZOS)
    path.parent.mkdir(parents=True, exist_ok=True)
    image.save(path)


if __name__ == "__main__":
    work = Path(sys.argv[1])
    model = build()
    render(model, work / "refs" / "pistolet.png", REFERENCE_YAW)
    for name, extra in (("gauche", 90), ("dos", 180), ("droite", 270)):
        render(model, work / "vues" / f"pistolet_{name}.png", REFERENCE_YAW + extra)
    print(f"reference and views -> {work}")
