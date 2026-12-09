"""Turns a textured TripoSG pistol (texturer_3d.py output) into clean flat-coloured parts, PEAK style.

The projected texture of a small, detailed object is noisy (streaks, background white bleeding in). Here every
triangle takes the median texture colour under it, background white is ignored, the colours are grouped into a
small palette (k-means), unknown or isolated triangles take the colour of their neighbours, and the result is
aligned into the procedural model's frame (+Z barrel, +Y up, meters) so the mod places it the same way.

Run with the texture environment:
  D:\\IA\\texture-env\\Scripts\\python.exe pistol_palette.py <textured.obj> <out_dir> [colours] [preview_dir]
"""
import sys
from collections import Counter
from pathlib import Path

import cv2
import numpy as np
import trimesh
from PIL import Image

import pistol_model
from pistol_ai_colors import align, sample_procedural
from pistol_model import Mesh, build


def face_colours(mesh, texture):
    """Median colour of the texture under each triangle (corners and centre)."""
    uv = np.asarray(mesh.visual.uv)
    h, w = texture.shape[:2]
    corners = uv[mesh.faces]                       # (F, 3, 2)
    samples = np.concatenate([corners, corners.mean(axis=1, keepdims=True),
                              (corners + corners.mean(axis=1, keepdims=True)) / 2], axis=1)
    x = np.clip((samples[..., 0] * (w - 1)).round().astype(int), 0, w - 1)
    y = np.clip(((1 - samples[..., 1]) * (h - 1)).round().astype(int), 0, h - 1)
    return np.median(texture[y, x].astype(float), axis=1)


def neighbours(mesh):
    lists = [[] for _ in range(len(mesh.faces))]
    for a, b in mesh.face_adjacency:
        lists[a].append(b)
        lists[b].append(a)
    return lists


def main():
    obj, out_dir = Path(sys.argv[1]), Path(sys.argv[2])
    k = int(sys.argv[3]) if len(sys.argv) > 3 else 7
    preview = Path(sys.argv[4]) if len(sys.argv) > 4 else None

    mesh = trimesh.load(obj, process=False, force="mesh")
    texture_path = next(obj.parent.glob("*_base_color.png"))
    texture = np.array(Image.open(texture_path).convert("RGB"))
    colours = face_colours(mesh, texture)

    # Background white that bled through the projection is not a colour of the object.
    known = ~((colours.min(axis=1) > 205) & (np.ptp(colours, axis=1) < 30))
    data = colours[known].astype(np.float32)
    criteria = (cv2.TERM_CRITERIA_EPS + cv2.TERM_CRITERIA_MAX_ITER, 50, 0.5)
    _, km_labels, centers = cv2.kmeans(data, k, None, criteria, 8, cv2.KMEANS_PP_CENTERS)
    labels = np.full(len(colours), -1)
    labels[known] = km_labels.ravel()

    near = neighbours(mesh)
    # Fill the unknown triangles from their neighbours, then smooth isolated speckles away.
    for _ in range(60):
        unknown = np.nonzero(labels < 0)[0]
        if len(unknown) == 0:
            break
        updates = {}
        for f in unknown:
            votes = [labels[n] for n in near[f] if labels[n] >= 0]
            if votes:
                updates[f] = Counter(votes).most_common(1)[0][0]
        for f, label in updates.items():
            labels[f] = label
    labels[labels < 0] = 0
    for _ in range(4):
        smoothed = labels.copy()
        for f in range(len(labels)):
            votes = Counter([labels[n] for n in near[f]] + [labels[f]])
            label, count = votes.most_common(1)[0]
            if count >= 3:
                smoothed[f] = label
        labels = smoothed

    # Matte, slightly richer palette: the projected colours come out washed by the render's lighting.
    palette = {}
    for i, c in enumerate(centers):
        hsv = cv2.cvtColor(np.uint8([[c]]), cv2.COLOR_RGB2HSV)[0, 0].astype(float)
        hsv[1] = min(255, hsv[1] * 1.15)
        rgb = cv2.cvtColor(np.uint8([[hsv]]), cv2.COLOR_HSV2RGB)[0, 0] / 255.0
        palette[f"part{i}"] = tuple(float(v) for v in rgb)

    # Into the procedural model's frame.
    procedural_points, _ = sample_procedural(build())
    verts = np.asarray(mesh.vertices, dtype=np.float64)
    transform = align(verts, procedural_points)
    aligned = trimesh.Trimesh(transform(verts), mesh.faces, process=False)
    aligned.merge_vertices()
    trimesh.repair.fix_normals(aligned)
    face_labels = labels  # face order is kept by merge_vertices
    out = Mesh()
    out.vertices = [tuple(v) for v in aligned.vertices]
    out.normals = [tuple(n) for n in aligned.vertex_normals]
    out.faces = [(f"part{label}", [(int(a), int(a)), (int(b), int(b)), (int(c), int(c))]) for (a, b, c), label in zip(aligned.faces, face_labels)]
    pistol_model.write_obj(out, out_dir, materials=palette)
    print("palette:", {name: tuple(round(v, 2) for v in rgb) for name, rgb in palette.items()})
    if preview:
        preview.mkdir(parents=True, exist_ok=True)
        for name, yaw, pitch in (("side", 90, 0), ("three_quarter", 130, -18), ("front", 200, -12)):
            pistol_model.render(out, preview / f"{out_dir.name}_{name}.png", yaw, pitch, materials=palette)


if __name__ == "__main__":
    main()
