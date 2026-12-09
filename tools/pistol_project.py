"""Colours a raw TripoSG pistol from its single reference image, with flat PEAK-style colour areas.

texturer_3d.py only turns the mesh around the vertical axis; a three-quarter reference seen slightly from above
then lands colours in the wrong places, and the generated side views disagree with each other. Here:
the reference is reduced to flat colour areas (k-means), the mesh orientation is searched in yaw, pitch and roll
(plus mirror) to fit the reference silhouette, every triangle takes the colour under its projected centre,
and the areas are smoothed. The result is aligned into the procedural model's frame like the other versions.

Run with the texture environment:
  D:\\IA\\texture-env\\Scripts\\python.exe pistol_project.py <mesh.glb> <reference.png> <out_dir> [colours] [faces] [preview_dir]
"""
import sys
from collections import Counter
from pathlib import Path

import cv2
import fast_simplification
import numpy as np
import trimesh
from PIL import Image

import pistol_model
from pistol_ai_colors import align, sample_procedural
from pistol_model import Mesh, build


def rotation(yaw, pitch, roll):
    y, p, r = np.radians([yaw, pitch, roll])
    ry = np.array([[np.cos(y), 0, np.sin(y)], [0, 1, 0], [-np.sin(y), 0, np.cos(y)]])
    rx = np.array([[1, 0, 0], [0, np.cos(p), -np.sin(p)], [0, np.sin(p), np.cos(p)]])
    rz = np.array([[np.cos(r), -np.sin(r), 0], [np.sin(r), np.cos(r), 0], [0, 0, 1]])
    return rz @ rx @ ry


def project(points, rot, mirror, box):
    p = points @ rot.T
    x, y = p[:, 0] * mirror, p[:, 1]
    x0, y0, x1, y1 = box
    sx = (x1 - x0) / max(np.ptp(x), 1e-6)
    sy = (y1 - y0) / max(np.ptp(y), 1e-6)
    u = x0 + (x - x.min()) * sx
    v = y1 - (y - y.min()) * sy
    return np.stack([u, v], axis=1), p[:, 2]


def silhouette(uv, faces, shape):
    s = np.zeros(shape, np.uint8)
    cv2.fillPoly(s, [np.round(uv[f]).astype(np.int32) for f in faces], 1)
    return s.astype(bool)


def main():
    glb, ref, out_dir = Path(sys.argv[1]), Path(sys.argv[2]), Path(sys.argv[3])
    k = int(sys.argv[4]) if len(sys.argv) > 4 else 7
    faces_wanted = int(sys.argv[5]) if len(sys.argv) > 5 else 6000
    preview = Path(sys.argv[6]) if len(sys.argv) > 6 else None

    # Reference reduced to flat colour areas.
    image = np.array(Image.open(ref).convert("RGB"))
    mask = ~((image.min(axis=2) > 235))
    mask = cv2.morphologyEx(mask.astype(np.uint8), cv2.MORPH_OPEN, np.ones((3, 3), np.uint8)).astype(bool)
    ys, xs = np.nonzero(mask)
    box = (xs.min(), ys.min(), xs.max(), ys.max())
    # Colours grouped by hue and chroma, lightness weighted down: a lit and a shaded side of the same part stay one
    # colour. Shiny white highlights are not a part's colour: left out, their triangles take their neighbours' colour.
    lab = cv2.cvtColor(image, cv2.COLOR_RGB2LAB).astype(np.float32)
    lightness, a_axis, b_axis = lab[..., 0] * 100 / 255, lab[..., 1] - 128, lab[..., 2] - 128
    chroma = np.hypot(a_axis, b_axis)
    highlight = (lightness > 82) & (chroma < 18)
    usable = mask & ~highlight
    features = np.stack([lightness[usable] * 0.35, a_axis[usable], b_axis[usable]], axis=1).astype(np.float32)
    criteria = (cv2.TERM_CRITERIA_EPS + cv2.TERM_CRITERIA_MAX_ITER, 50, 0.5)
    _, pixel_labels, _ = cv2.kmeans(features, k, None, criteria, 6, cv2.KMEANS_PP_CENTERS)
    label_image = np.full(mask.shape, -1, int)
    label_image[usable] = pixel_labels.ravel()
    # Matte base colour of each part: the median of its mid-tones.
    centers = []
    flat_pixels, flat_light = image[usable], lightness[usable]
    for i in range(k):
        member = pixel_labels.ravel() == i
        mid = member & (flat_light > 25) & (flat_light < 75)
        chosen = flat_pixels[mid] if mid.sum() > 50 else flat_pixels[member]
        centers.append(np.median(chosen, axis=0) if len(chosen) else np.array([128, 128, 128]))
    centers = np.array(centers, dtype=np.float32)

    scene = trimesh.load(glb, force="mesh")
    verts, faces = np.asarray(scene.vertices, np.float32), np.asarray(scene.faces, np.int32)
    verts, faces = fast_simplification.simplify(verts, faces, target_reduction=max(0.0, 1 - faces_wanted / len(faces)))
    verts = verts.astype(np.float64)
    verts -= (verts.min(axis=0) + verts.max(axis=0)) / 2

    # Orientation that best fits the reference silhouette (coarse grid, then a finer one around the best).
    small = cv2.resize(mask.astype(np.uint8), (256, 256), interpolation=cv2.INTER_NEAREST).astype(bool)
    k_small = 256 / mask.shape[1]
    small_box = tuple(int(b * k_small) for b in box)

    def score(yaw, pitch, roll, mirror):
        uv, _ = project(verts, rotation(yaw, pitch, roll), mirror, small_box)
        s = silhouette(uv, faces[::3], small.shape)
        return (s & small).sum() / max((s | small).sum(), 1)

    best = max(((score(y, p, r, m), y, p, r, m) for m in (1, -1) for y in range(0, 360, 15) for p in (-30, -15, 0, 15, 30) for r in (-15, 0, 15)))
    _, yb, pb, rb, mb = best
    best = max(((score(y, p, r, mb), y, p, r, mb) for y in range(yb - 12, yb + 13, 3) for p in range(pb - 10, pb + 11, 5) for r in range(rb - 10, rb + 11, 5)))
    iou, yb, pb, rb, mb = best
    print(f"orientation: yaw {yb}, pitch {pb}, roll {rb}, mirror {mb}, silhouette overlap {iou:.2f}")

    # Every triangle takes the flat colour under its projected centre (and corners, by vote).
    rot = rotation(yb, pb, rb)
    uv, _ = project(verts, rot, mb, box)
    tri_uv = uv[faces]
    samples = np.concatenate([tri_uv, tri_uv.mean(axis=1, keepdims=True), tri_uv.mean(axis=1, keepdims=True)], axis=1)
    sx = np.clip(samples[..., 0].round().astype(int), 0, mask.shape[1] - 1)
    sy = np.clip(samples[..., 1].round().astype(int), 0, mask.shape[0] - 1)
    votes = label_image[sy, sx]
    labels = np.array([Counter(v[v >= 0]).most_common(1)[0][0] if (v >= 0).any() else -1 for v in votes])

    mesh = trimesh.Trimesh(verts, faces, process=False)
    near = [[] for _ in range(len(faces))]
    for a, b in mesh.face_adjacency:
        near[a].append(b)
        near[b].append(a)
    for _ in range(60):
        unknown = np.nonzero(labels < 0)[0]
        if len(unknown) == 0:
            break
        for f in unknown:
            vals = [labels[n] for n in near[f] if labels[n] >= 0]
            if vals:
                labels[f] = Counter(vals).most_common(1)[0][0]
    labels[labels < 0] = 0
    for _ in range(5):
        smoothed = labels.copy()
        for f in range(len(labels)):
            c = Counter([labels[n] for n in near[f]] + [labels[f]])
            label, count = c.most_common(1)[0]
            if count >= 3:
                smoothed[f] = label
        labels = smoothed

    palette = {}
    for i, c in enumerate(centers):
        hsv = cv2.cvtColor(np.uint8([[c]]), cv2.COLOR_RGB2HSV)[0, 0].astype(float)
        hsv[1] = min(255, hsv[1] * 1.1)
        rgb = cv2.cvtColor(np.uint8([[hsv]]), cv2.COLOR_HSV2RGB)[0, 0] / 255.0
        palette[f"part{i}"] = tuple(float(v) for v in rgb)

    procedural_points, _ = sample_procedural(build())
    transform = align(verts, procedural_points)
    aligned = trimesh.Trimesh(transform(verts), faces, process=False)
    trimesh.repair.fix_normals(aligned)
    out = Mesh()
    out.vertices = [tuple(v) for v in aligned.vertices]
    out.normals = [tuple(n) for n in aligned.vertex_normals]
    out.faces = [(f"part{label}", [(int(a), int(a)), (int(b), int(b)), (int(c), int(c))]) for (a, b, c), label in zip(aligned.faces, labels)]
    pistol_model.write_obj(out, out_dir, materials=palette)
    if preview:
        preview.mkdir(parents=True, exist_ok=True)
        for name, yaw, pitch in (("side", 90, 0), ("three_quarter", 130, -18), ("other_side", 270, -10)):
            pistol_model.render(out, preview / f"{out_dir.name}_{name}.png", yaw, pitch, materials=palette)


if __name__ == "__main__":
    main()
