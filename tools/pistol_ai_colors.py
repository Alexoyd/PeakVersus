"""Colours the TripoSG version of the prank pistol with the exact part colours of the procedural model.

Projecting the reference image (texturer_3d.py) smears colours on a small, detailed object. Instead: the TripoSG
mesh is simplified, aligned on the procedural model (rotation search around the vertical axis, mirror, then a
few rigid fitting steps), and every triangle takes the material of the nearest point of the procedural model.
The result is written in the procedural model's frame (+Z barrel, +Y up, meters) and format (one material per
part), so the mod places it exactly like the procedural one.

Run with the texture environment (trimesh, scipy, fast_simplification):
  D:\\IA\\texture-env\\Scripts\\python.exe pistol_ai_colors.py <in.glb> <out_dir> [preview_dir] [faces]
"""
import sys
from pathlib import Path

import fast_simplification
import numpy as np
import trimesh
from scipy.spatial import cKDTree

import pistol_model
from pistol_model import MATERIALS, Mesh, build


def sample_procedural(mesh, per_area=400000, seed=1):
    """Points on the procedural model's surface, each with its material index."""
    rng = np.random.default_rng(seed)
    verts = np.array(mesh.vertices)
    names = list(MATERIALS)
    points, labels = [], []
    for material, corners in mesh.faces:
        a, b, c = (verts[v] for v, _ in corners)
        area = np.linalg.norm(np.cross(b - a, c - a)) / 2
        count = max(1, int(area * per_area))
        r1, r2 = rng.random(count), rng.random(count)
        flip = r1 + r2 > 1
        r1[flip], r2[flip] = 1 - r1[flip], 1 - r2[flip]
        points.append(a + (b - a) * r1[:, None] + (c - a) * r2[:, None])
        labels.append(np.full(count, names.index(material)))
    return np.vstack(points), np.concatenate(labels)


def rot_y(deg):
    r = np.radians(deg)
    return np.array([[np.cos(r), 0, np.sin(r)], [0, 1, 0], [-np.sin(r), 0, np.cos(r)]])


def normalise(points):
    center = (points.min(axis=0) + points.max(axis=0)) / 2
    scale = np.linalg.norm(points.max(axis=0) - points.min(axis=0))
    return center, scale


def chamfer(a, b, tree_b):
    d_ab, _ = tree_b.query(a)
    d_ba, _ = cKDTree(a).query(b)
    return d_ab.mean() + d_ba.mean()


def align(source, target):
    """Similarity transform (scale, rotation, translation) putting source points onto target points."""
    s_center, s_scale = normalise(source)
    t_center, t_scale = normalise(target)
    src = (source - s_center) / s_scale
    tgt = (target - t_center) / t_scale
    rng = np.random.default_rng(0)
    src_s = src[rng.choice(len(src), min(4000, len(src)), replace=False)]
    tgt_s = tgt[rng.choice(len(tgt), min(4000, len(tgt)), replace=False)]
    tree = cKDTree(tgt_s)
    best = None
    for mirror in (1, -1):
        m = np.diag([mirror, 1, 1])
        for angle in range(0, 360, 5):
            r = rot_y(angle) @ m
            score = chamfer(src_s @ r.T, tgt_s, tree)
            if best is None or score < best[0]:
                best = (score, r)
    rotation = best[1]
    # Rigid refinement (ICP with Kabsch), still in normalised space.
    current = src_s @ rotation.T
    total = rotation
    offset = np.zeros(3)
    for _ in range(25):
        _, idx = tree.query(current)
        matched = tgt_s[idx]
        mc, tc = current.mean(axis=0), matched.mean(axis=0)
        h = (current - mc).T @ (matched - tc)
        u, _, vt = np.linalg.svd(h)
        d = np.sign(np.linalg.det(vt.T @ u.T))
        step = vt.T @ np.diag([1, 1, d]) @ u.T
        current = (current - mc) @ step.T + tc
        total = step @ total
        offset = (offset - mc) @ step.T + tc
    final = chamfer(current, tgt_s, tree)
    print(f"alignment: coarse chamfer {best[0]:.4f}, refined {final:.4f}")

    def transform(points):
        p = (points - s_center) / s_scale
        p = p @ total.T + offset
        return p * t_scale + t_center
    return transform


def main():
    glb, out_dir = Path(sys.argv[1]), Path(sys.argv[2])
    preview = Path(sys.argv[3]) if len(sys.argv) > 3 else None
    faces_wanted = int(sys.argv[4]) if len(sys.argv) > 4 else 3000

    procedural = build()
    target_points, target_labels = sample_procedural(procedural)

    scene = trimesh.load(glb, force="mesh")
    verts, faces = np.asarray(scene.vertices, dtype=np.float64), np.asarray(scene.faces)
    reduction = max(0.0, 1 - faces_wanted / len(faces))
    verts, faces = fast_simplification.simplify(verts.astype(np.float32), faces.astype(np.int32), target_reduction=reduction)
    verts = verts.astype(np.float64)
    print(f"simplified to {len(faces)} faces")

    transform = align(verts, target_points)
    verts = transform(verts)
    ai = trimesh.Trimesh(verts, faces, process=True)
    trimesh.repair.fix_normals(ai)
    normals = ai.vertex_normals

    # Each triangle takes the part colour nearest to its centre; ties smoothed by voting with its 3 corners.
    tree = cKDTree(target_points)
    _, face_idx = tree.query(ai.triangles_center)
    _, vert_idx = tree.query(ai.vertices)
    vert_labels = target_labels[vert_idx]
    labels = []
    for f, i in zip(ai.faces, face_idx):
        votes = list(vert_labels[f]) + [target_labels[i]] * 2
        labels.append(max(set(votes), key=votes.count))

    names = list(MATERIALS)
    mesh = Mesh()
    mesh.vertices = [tuple(v) for v in ai.vertices]
    mesh.normals = [tuple(n) for n in normals]
    mesh.faces = [(names[label], [(int(a), int(a)), (int(b), int(b)), (int(c), int(c))]) for (a, b, c), label in zip(ai.faces, labels)]
    pistol_model.write_obj(mesh, out_dir)
    if preview:
        preview.mkdir(parents=True, exist_ok=True)
        for name, yaw, pitch in (("side", 90, 0), ("three_quarter", 130, -18), ("front", 200, -12)):
            pistol_model.render(mesh, preview / f"pistol_ia_{name}.png", yaw, pitch)
        print(f"previews -> {preview}")


if __name__ == "__main__":
    main()
