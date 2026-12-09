"""Turns full-resolution TripoSG meshes of the prank pistol into the game model, as close as possible to the reference.

For every candidate mesh (one per seed):
1. the camera of the reference image is found (rotation, scale, position, mild perspective) by matching silhouettes;
2. the reference is cut into material areas (orange body, brass, green glass, wood, rope, cork, dark metal);
3. every visible triangle takes the material it shows in the reference; hidden triangles take the material of their
   mirror image across the pistol's symmetry plane; the areas are then smoothed so their borders follow the creases;
4. the candidate's score is how well its silhouette and its colours match the reference.
The best candidate is simplified material by material (borders kept), given smooth normals with sharp creases, put in
the frame the game expects (barrel +Z, up +Y) and written as OBJ + MTL with the points the C# code needs.

Run with the TripoSG environment (pymeshlab, trimesh, scipy, cv2):
  D:\\IA\\3d-triposg\\.venv\\Scripts\\python.exe pistol_hq.py <reference.png> <out_dir> <faces> <mesh.ply> [mesh.ply ...]
"""
import json
import math
import sys
import time
from pathlib import Path

import cv2
import numpy as np
import trimesh
from PIL import Image
from scipy import ndimage, optimize, sparse
from scipy.sparse import csgraph
from scipy.spatial import cKDTree

MATERIALS = ["orange", "brass", "green", "wood", "rope", "cork", "dark"]
# Points of the 1024 px reference (refs/pistolet_edit.png) showing each material, lit and shaded.
SAMPLES = {
    "orange": [(380, 460), (700, 440), (560, 500), (420, 520), (720, 480), (330, 430), (760, 400)],
    "brass": [(815, 450), (540, 300), (507, 470), (850, 520), (500, 628), (340, 818), (812, 335), (330, 300), (440, 600)],
    "green": [(450, 320), (400, 350), (470, 300), (420, 300)],
    "wood": [(380, 760), (300, 740), (350, 580), (410, 650), (340, 770)],
    "rope": [(320, 600), (300, 700), (380, 725), (595, 420), (610, 480), (430, 630)],
    "cork": [(900, 420), (930, 450), (960, 470)],
    "dark": [(300, 360), (480, 590), (600, 340)],
}
CORK_X = 790          # in the reference, brown right of the muzzle ring is the cork, brown left of it is the grip wood
WORK_FACES = 160_000  # resolution the materials are decided at
ALIGN_FACES = 12_000  # resolution the camera is searched at


# ---------------------------------------------------------------- reference

def lab_features(rgb):
    lab = cv2.cvtColor(rgb.reshape(-1, 1, 3).astype(np.uint8), cv2.COLOR_RGB2LAB).reshape(-1, 3).astype(np.float32)
    return np.stack([lab[:, 0] * 100 / 255 * 0.5, lab[:, 1] - 128, lab[:, 2] - 128], axis=1)


def mode_filter(labels, n, size):
    votes = np.stack([cv2.boxFilter((labels == i).astype(np.float32), -1, (size, size)) for i in range(n)])
    out = votes.argmax(axis=0)
    out[labels < 0] = -1
    return out


def reference(path):
    image = np.array(Image.open(path).convert("RGB"))
    h, w, _ = image.shape
    solid = (image.min(axis=2) < 238).astype(np.uint8)
    solid = cv2.morphologyEx(solid, cv2.MORPH_OPEN, np.ones((3, 3), np.uint8))
    filled = solid.copy()
    cv2.floodFill(filled, np.zeros((h + 2, w + 2), np.uint8), (0, 0), 2)
    silhouette = filled != 2
    # Material of every pixel: nearest sample pixels in colour (brown is one family, split by side afterwards).
    family = {"orange": 0, "brass": 1, "green": 2, "wood": 3, "rope": 4, "cork": 3, "dark": 6}
    feats, owners = [], []
    for name, points in SAMPLES.items():
        for x, y in points:
            patch = image[y - 3:y + 4, x - 3:x + 4].reshape(-1, 3)
            feats.append(lab_features(patch))
            owners += [family[name]] * len(patch)
    tree = cKDTree(np.concatenate(feats))
    owners = np.array(owners)
    ys, xs = np.nonzero(silhouette)
    pixel_feats = lab_features(image[ys, xs])
    _, nearest = tree.query(pixel_feats, k=7)
    votes = owners[nearest]
    chosen = np.array([np.bincount(v, minlength=7).argmax() for v in votes])
    labels = np.full((h, w), -1, int)
    labels[ys, xs] = chosen
    columns = np.arange(w)[None, :]
    labels[(labels == 3) & (columns > CORK_X)] = 5
    labels[(labels == 4) & (columns > CORK_X + 80)] = 5  # lit cork looks like rope; there is no rope out there
    # Shine is no material: highlights take the material around them.
    lightness, chroma = pixel_feats[:, 0] * 2, np.hypot(pixel_feats[:, 1], pixel_feats[:, 2])
    shine = (lightness > 86) & (chroma < 16)
    labels[ys[shine], xs[shine]] = -2
    unknown = labels == -2
    if unknown.any():
        _, (iy, ix) = ndimage.distance_transform_edt(labels < 0, return_indices=True)
        filled_labels = labels[iy, ix]
        labels[unknown] = filled_labels[unknown]
    labels = mode_filter(labels, len(MATERIALS), 5)
    labels[~silhouette] = -1
    # Colour of each material in the light, shine left out: the median of its brighter half.
    lab_l = lab_features(image.reshape(-1, 3))[:, 0].reshape(h, w) * 2
    colours = {}
    for i, name in enumerate(MATERIALS):
        member = labels == i
        light = lab_l[member]
        if not len(light):
            colours[name] = [0.5, 0.5, 0.5]
            continue
        lo, hi = np.percentile(light, [55, 85])
        pick = image[member & (lab_l >= lo) & (lab_l <= hi)]
        colours[name] = (np.median(pick if len(pick) else image[member], axis=0) / 255).tolist()
    return image, silhouette, labels, colours


# ---------------------------------------------------------------- mesh

def simplify(v, f, faces):
    import pymeshlab  # only in the TripoSG environment

    ms = pymeshlab.MeshSet()
    ms.add_mesh(pymeshlab.Mesh(vertex_matrix=v, face_matrix=f.astype(np.int32)))
    ms.meshing_decimation_quadric_edge_collapse(targetfacenum=faces, preservenormal=True, qualitythr=0.5,
                                                planarquadric=True, optimalplacement=True)
    m = ms.current_mesh()
    return m.vertex_matrix().astype(np.float64), m.face_matrix().astype(np.int64)


def load(path, faces):
    import pymeshlab  # only in the TripoSG environment

    ms = pymeshlab.MeshSet()
    ms.load_new_mesh(str(path))
    ms.meshing_remove_duplicate_vertices()
    ms.meshing_remove_unreferenced_vertices()
    try:
        ms.meshing_remove_connected_component_by_diameter(mincomponentdiag=pymeshlab.PercentageValue(2))
    except Exception:
        pass
    if ms.current_mesh().face_number() > faces:
        ms.meshing_decimation_quadric_edge_collapse(targetfacenum=faces, preservenormal=True, qualitythr=0.5,
                                                    planarquadric=True, optimalplacement=True)
    m = ms.current_mesh()
    v, f = m.vertex_matrix().astype(np.float64), m.face_matrix().astype(np.int64)
    v -= (v.min(axis=0) + v.max(axis=0)) / 2
    v /= np.linalg.norm(v, axis=1).max()
    return v, f


def rotation(yaw, pitch, roll):
    y, p, r = np.radians([yaw, pitch, roll])
    ry = np.array([[np.cos(y), 0, np.sin(y)], [0, 1, 0], [-np.sin(y), 0, np.cos(y)]])
    rx = np.array([[1, 0, 0], [0, np.cos(p), -np.sin(p)], [0, np.sin(p), np.cos(p)]])
    rz = np.array([[np.cos(r), -np.sin(r), 0], [np.sin(r), np.cos(r), 0], [0, 0, 1]])
    return rz @ rx @ ry


class Camera:
    """yaw, pitch, roll (degrees), scale, centre x/y (reference pixels), perspective, mirror."""

    def __init__(self, yaw, pitch, roll, scale, cx, cy, persp, mirror):
        self.p = np.array([yaw, pitch, roll, scale, cx, cy, persp], float)
        self.mirror = mirror

    def view(self, v):
        q = v @ rotation(*self.p[:3]).T
        q[:, 0] *= self.mirror
        return q

    def project(self, v, factor=1.0):
        q = self.view(v)
        k = 1.0 / np.clip(1.0 - self.p[6] * q[:, 2], 0.2, None)
        u = (self.p[4] + self.p[3] * q[:, 0] * k) * factor
        w = (self.p[5] - self.p[3] * q[:, 1] * k) * factor
        return np.stack([u, w], axis=1), q[:, 2]


def raster(uv, faces, shape):
    # One triangle at a time: fillPoly with many polygons fills by the even-odd rule, and overlapping triangles
    # (front and back of the same part) would cancel out.
    img = np.zeros(shape, np.uint8)
    pts = np.round(uv[faces] * 4).astype(np.int32)
    for tri in pts:
        cv2.fillConvexPoly(img, tri, 1, lineType=cv2.LINE_8, shift=2)
    return img.astype(bool)


def iou(a, b):
    return (a & b).sum() / max((a | b).sum(), 1)


def fit_box(v, faces, rot_params, mirror, box):
    cam = Camera(*rot_params, 1.0, 0.0, 0.0, 0.0, mirror)
    uv, _ = cam.project(v)
    w, h = np.ptp(uv[:, 0]), np.ptp(uv[:, 1])
    x0, y0, x1, y1 = box
    scale = math.sqrt(((x1 - x0) / max(w, 1e-6)) * ((y1 - y0) / max(h, 1e-6)))
    cx = (x0 + x1) / 2 - scale * (uv[:, 0].min() + uv[:, 0].max()) / 2
    cy = (y0 + y1) / 2 - scale * (uv[:, 1].min() + uv[:, 1].max()) / 2
    return Camera(*rot_params, scale, cx, cy, 0.0, mirror)


def find_camera(v, f, silhouette):
    h, w = silhouette.shape
    ys, xs = np.nonzero(silhouette)
    box = (xs.min(), ys.min(), xs.max(), ys.max())
    few = f[np.random.default_rng(0).choice(len(f), min(len(f), 4000), replace=False)]
    small = cv2.resize(silhouette.astype(np.uint8), (256, 256), interpolation=cv2.INTER_AREA) > 0
    k = 256 / w

    def score(cam, faces, target, factor):
        uv, _ = cam.project(v, factor)
        return iou(raster(uv, faces, target.shape), target)

    coarse = []
    for mirror in (1, -1):
        for yaw in range(0, 360, 15):
            for pitch in range(-45, 46, 15):
                for roll in range(-30, 31, 15):
                    cam = fit_box(v, f, (yaw, pitch, roll), mirror, box)
                    coarse.append((score(cam, few, small, k), cam))
    coarse.sort(key=lambda t: -t[0])
    mid = cv2.resize(silhouette.astype(np.uint8), (384, 384), interpolation=cv2.INTER_AREA) > 0
    km = 384 / w
    best = None
    for start_score, cam in coarse[:6]:
        mirror = cam.mirror

        def loss(p):
            c = Camera(*p, mirror)
            return -score(c, f, mid, km)

        steps = np.array([8, 8, 8, cam.p[3] * 0.05, 12, 12, 0.08])
        simplex = np.vstack([cam.p] + [cam.p + np.eye(7)[i] * steps[i] for i in range(7)])
        res = optimize.minimize(loss, cam.p, method="Nelder-Mead",
                                options={"initial_simplex": simplex, "maxiter": 700, "xatol": 0.05, "fatol": 1e-4})
        if best is None or res.fun < best[0]:
            best = (res.fun, Camera(*res.x, mirror))
    cam = best[1]
    full_iou = score(cam, f, silhouette, 1.0)
    return cam, full_iou


# ---------------------------------------------------------------- materials on the mesh

def face_ids(cam, v, f, shape):
    uv, depth = cam.project(v)
    q = cam.view(v)
    normals = np.cross(q[f[:, 1]] - q[f[:, 0]], q[f[:, 2]] - q[f[:, 0]])
    normals /= np.linalg.norm(normals, axis=1, keepdims=True) + 1e-12
    facing = normals[:, 2]
    order = np.argsort(depth[f].mean(axis=1))
    buf = np.zeros(shape + (3,), np.uint8)
    pts = np.round(uv[f] * 4).astype(np.int32)
    for i in order:
        if facing[i] <= 0.02:
            continue
        n = int(i) + 1
        cv2.fillPoly(buf, [pts[i]], (n & 255, (n >> 8) & 255, (n >> 16) & 255), lineType=cv2.LINE_8, shift=2)
    ids = buf[..., 0].astype(np.int64) | (buf[..., 1].astype(np.int64) << 8) | (buf[..., 2].astype(np.int64) << 16)
    return ids - 1, facing


def symmetry_plane(v, f):
    mesh = trimesh.Trimesh(v, f, process=False)
    pts, _ = trimesh.sample.sample_surface(mesh, 20000, seed=1)
    centre = pts.mean(axis=0)
    _, _, axes = np.linalg.svd(pts - centre, full_matrices=False)
    tree = cKDTree(pts)

    def reflect(p, n, d):
        return p - 2 * ((p @ n) - d)[:, None] * n

    def loss(x):
        n = np.array([math.sin(x[0]) * math.cos(x[1]), math.sin(x[0]) * math.sin(x[1]), math.cos(x[0])])
        dist, _ = tree.query(reflect(pts[::4], n, x[2]))
        return dist.mean()

    best = None
    for axis in axes:
        n0 = axis / np.linalg.norm(axis)
        x0 = [math.acos(np.clip(n0[2], -1, 1)), math.atan2(n0[1], n0[0]), float(centre @ n0)]
        res = optimize.minimize(loss, x0, method="Nelder-Mead", options={"xatol": 1e-4, "fatol": 1e-6, "maxiter": 400})
        if best is None or res.fun < best.fun:
            best = res
    x = best.x
    n = np.array([math.sin(x[0]) * math.cos(x[1]), math.sin(x[0]) * math.sin(x[1]), math.cos(x[0])])
    return n, x[2], best.fun


def adjacency(v, f):
    mesh = trimesh.Trimesh(v, f, process=False)
    pairs = mesh.face_adjacency
    angles = mesh.face_adjacency_angles
    edges = mesh.face_adjacency_edges
    length = np.linalg.norm(v[edges[:, 0]] - v[edges[:, 1]], axis=1)
    weight = length / length.mean() * (0.12 + 0.88 * np.exp(-(angles / math.radians(28)) ** 2))
    n = len(f)
    w = sparse.coo_matrix((np.r_[weight, weight], (np.r_[pairs[:, 0], pairs[:, 1]], np.r_[pairs[:, 1], pairs[:, 0]])),
                          shape=(n, n)).tocsr()
    return w, pairs


def label_mesh(cam, v, f, ref_labels):
    n_mat = len(MATERIALS)
    ids, facing = face_ids(cam, v, f, ref_labels.shape)
    valid = (ids >= 0) & (ref_labels >= 0)
    counts = np.bincount(ids[valid] * n_mat + ref_labels[valid], minlength=len(f) * n_mat).reshape(len(f), n_mat)
    pixels = counts.sum(axis=1)
    prob = (counts + 0.3) / (pixels[:, None] + 0.3 * n_mat)
    conf = np.clip((facing - 0.12) / 0.45, 0, 1) * np.clip(pixels / 4.0, 0, 1)
    normal, offset, sym_err = symmetry_plane(v, f)
    labels = solve_labels(v, f, prob, conf, normal, offset)

    # Agreement with the reference, pixel by pixel, over what the camera sees.
    seen = valid
    agree_px = (labels[ids[seen]] == ref_labels[seen]).mean() if seen.any() else 0.0
    return labels, agree_px, sym_err, normal, offset


def solve_labels(v, f, prob, conf, normal, offset, lam=1.1, diffusion=0):
    """Material of every face from per-face probabilities and confidences (0 = unseen).

    Hidden faces take the material of their mirror image across the symmetry plane; unseen ones take their
    neighbours'; then the areas are smoothed so their borders follow creases, and specks are removed.
    diffusion > 0 first spreads the probabilities over the surface (slowly across creases): borders then follow
    smooth curves instead of the zigzag of single faces."""
    n_mat = prob.shape[1]
    centres = v[f].mean(axis=1)
    mirrored = centres - 2 * ((centres @ normal) - offset)[:, None] * normal
    _, partner = cKDTree(centres).query(mirrored)
    pc = conf[partner]
    fused = (conf[:, None] * prob + pc[:, None] * prob[partner]) / np.maximum(conf + pc, 1e-6)[:, None]
    fused_conf = np.clip(conf + pc, 0, 1)

    w, pairs = adjacency(v, f)
    if diffusion:
        degree0 = np.asarray(w.sum(axis=1)).ravel()[:, None]
        anchor = fused_conf[:, None] * 1.5
        field = fused * (fused_conf[:, None] > 0)
        for _ in range(diffusion):
            field = (anchor * fused + w @ field) / (anchor + degree0)
        total = field.sum(axis=1, keepdims=True)
        seen_now = total[:, 0] > 1e-6
        fused = np.where(seen_now[:, None], field / np.maximum(total, 1e-9), fused)
        fused_conf = np.where(seen_now, np.maximum(fused_conf, 0.5), fused_conf)
    unary = -np.log(np.clip(fused, 1e-4, 1)) * fused_conf[:, None] * 2.0
    labels = np.where(fused_conf > 0, fused.argmax(axis=1), -1)
    # Unseen faces first take their neighbours' material.
    for _ in range(400):
        unknown = labels < 0
        if not unknown.any():
            break
        onehot = sparse.csr_matrix((np.ones((~unknown).sum()), (np.nonzero(~unknown)[0], labels[~unknown])),
                                   shape=(len(f), n_mat))
        near = (w @ onehot).toarray()
        has = near.sum(axis=1) > 0
        fill = unknown & has
        labels[fill] = near[fill].argmax(axis=1)
    labels[labels < 0] = 0
    # Smoothing (iterated conditional modes): agree with neighbours, cut along creases.
    degree = np.asarray(w.sum(axis=1)).ravel()
    rng = np.random.default_rng(3)
    for it in range(60):
        onehot = sparse.csr_matrix((np.ones(len(f)), (np.arange(len(f)), labels)), shape=(len(f), n_mat))
        agree = (w @ onehot).toarray()
        cost = unary + lam * (degree[:, None] - agree)
        new = cost.argmin(axis=1)
        update = rng.random(len(f)) < 0.5
        changed = (new != labels) & update
        labels[changed] = new[changed]
        if changed.sum() == 0 and it > 10:
            break
    return remove_islands(labels, v, f, pairs, n_mat)


def remove_islands(labels, v, f, pairs, n_mat, keep=0.0025):
    area = trimesh.Trimesh(v, f, process=False).area_faces
    total = area.sum()
    for _ in range(3):
        same = labels[pairs[:, 0]] == labels[pairs[:, 1]]
        p = pairs[same]
        g = sparse.coo_matrix((np.ones(len(p)), (p[:, 0], p[:, 1])), shape=(len(f), len(f)))
        count, comp = csgraph.connected_components(g, directed=False)
        comp_area = np.bincount(comp, weights=area, minlength=count)
        small = comp_area[comp] < keep * total
        if not small.any():
            break
        # Each small island takes the material it shares the longest border with.
        border = pairs[~same]
        a, b = border[:, 0], border[:, 1]
        votes = np.zeros((count, n_mat))
        np.add.at(votes, (comp[a], labels[b]), 1)
        np.add.at(votes, (comp[b], labels[a]), 1)
        target = votes.argmax(axis=1)
        changed = small & (votes[comp].sum(axis=1) > 0)
        labels = labels.copy()
        labels[changed] = target[comp[changed]]
    return labels


# ---------------------------------------------------------------- output

def decimate_by_material(v, f, labels, target):
    import pymeshlab  # only in the TripoSG environment

    area = trimesh.Trimesh(v, f, process=False).area_faces
    verts, faces, mats = [], [], []
    offset = 0
    for m in np.unique(labels):
        sub = f[labels == m]
        used, inverse = np.unique(sub, return_inverse=True)
        sv, sf = v[used], inverse.reshape(-1, 3)
        want = max(80, int(target * area[labels == m].sum() / area.sum()))
        ms = pymeshlab.MeshSet()
        ms.add_mesh(pymeshlab.Mesh(vertex_matrix=sv, face_matrix=sf.astype(np.int32)))
        if len(sf) > want:
            ms.meshing_decimation_quadric_edge_collapse(targetfacenum=want, preserveboundary=True, boundaryweight=3.0,
                                                        preservenormal=True, qualitythr=0.4, planarquadric=True,
                                                        optimalplacement=True, preservetopology=True)
        cm = ms.current_mesh()
        verts.append(cm.vertex_matrix())
        faces.append(cm.face_matrix() + offset)
        mats.append(np.full(len(cm.face_matrix()), m))
        offset += len(cm.vertex_matrix())
    v2, f2, l2 = np.concatenate(verts), np.concatenate(faces), np.concatenate(mats)
    # Borders were kept on both sides: weld them back.
    key = np.round(v2 / 1e-5).astype(np.int64)
    _, first, inverse = np.unique(key, axis=0, return_index=True, return_inverse=True)
    return v2[first], inverse.reshape(-1)[f2], l2


def corner_normals(v, f, crease_deg=38.0):
    fn = np.cross(v[f[:, 1]] - v[f[:, 0]], v[f[:, 2]] - v[f[:, 0]])
    area2 = np.linalg.norm(fn, axis=1, keepdims=True)
    unit = fn / (area2 + 1e-12)
    incident = [[] for _ in range(len(v))]
    for fi, tri in enumerate(f):
        for c in tri:
            incident[c].append(fi)
    cos_limit = math.cos(math.radians(crease_deg))
    normals = np.zeros((len(f), 3, 3))
    for fi, tri in enumerate(f):
        for k, c in enumerate(tri):
            around = incident[c]
            ok = [g for g in around if unit[g] @ unit[fi] >= cos_limit]
            n = fn[ok].sum(axis=0)
            normals[fi, k] = n / (np.linalg.norm(n) + 1e-12)
    return normals


def game_frame(v, f, labels, normal, offset, target_length):
    """Barrel along +Z (towards the cork), up +Y, symmetry plane at X = 0."""
    centres = v[f].mean(axis=1)
    x_axis = normal / np.linalg.norm(normal)
    barrel_pts = centres[np.isin(labels, [MATERIALS.index("orange"), MATERIALS.index("cork")])]
    flat = barrel_pts - np.outer(barrel_pts @ x_axis, x_axis)
    _, _, axes = np.linalg.svd(flat - flat.mean(axis=0), full_matrices=False)
    z_axis = axes[0] - (axes[0] @ x_axis) * x_axis
    z_axis /= np.linalg.norm(z_axis)
    cork = centres[labels == MATERIALS.index("cork")]
    if len(cork) and (cork.mean(axis=0) - centres.mean(axis=0)) @ z_axis < 0:
        z_axis = -z_axis
    y_axis = np.cross(z_axis, x_axis)
    wood = centres[labels == MATERIALS.index("wood")]
    if len(wood) and (wood.mean(axis=0) - centres.mean(axis=0)) @ y_axis > 0:
        y_axis, x_axis = -y_axis, -x_axis
    basis = np.stack([x_axis, y_axis, z_axis])
    origin = normal / np.linalg.norm(normal) * offset  # a point of the symmetry plane
    q = (v - origin) @ basis.T
    q[:, 1:] -= (q[:, 1:].min(axis=0) + q[:, 1:].max(axis=0)) / 2
    q *= target_length / np.ptp(q[:, 2])
    return q


def write_obj(out_dir, v, f, labels, normals, colours):
    out_dir.mkdir(parents=True, exist_ok=True)
    lines = ["# PEAK Versus prank pistol (TripoSG from the Qwen reference, tools/pistol_hq.py)", "mtllib pistol.mtl"]
    lines += [f"v {a:.5f} {b:.5f} {c:.5f}" for a, b, c in v]
    flat_n = normals.reshape(-1, 3)
    key = np.round(flat_n * 1000).astype(np.int32)
    uniq, inverse = np.unique(key, axis=0, return_inverse=True)
    inverse = inverse.reshape(-1)
    unit = uniq / np.linalg.norm(uniq, axis=1, keepdims=True).clip(1e-9)
    lines += [f"vn {a:.4f} {b:.4f} {c:.4f}" for a, b, c in unit]
    corner_n = inverse.reshape(-1, 3)
    for m in range(len(MATERIALS)):
        rows = np.nonzero(labels == m)[0]
        if not len(rows):
            continue
        lines.append(f"usemtl {MATERIALS[m]}")
        for r in rows:
            a, b, c = f[r] + 1
            na, nb, nc = corner_n[r] + 1
            lines.append(f"f {a}//{na} {b}//{nb} {c}//{nc}")
    (out_dir / "pistol.obj").write_text("\n".join(lines) + "\n", encoding="ascii")
    mtl = []
    for name in MATERIALS:
        r, g, b = colours[name]
        mtl += [f"newmtl {name}", f"Kd {r:.4f} {g:.4f} {b:.4f}", ""]
    (out_dir / "pistol.mtl").write_text("\n".join(mtl), encoding="ascii")


def preview_labels(path, image, cam, v, f, labels, colours):
    """The labelled mesh drawn from the reference camera, beside the reference."""
    uv, depth = cam.project(v)
    q = cam.view(v)
    n = np.cross(q[f[:, 1]] - q[f[:, 0]], q[f[:, 2]] - q[f[:, 0]])
    n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-12
    light = np.array([-0.4, 0.6, 0.7])
    light /= np.linalg.norm(light)
    shade = 0.45 + 0.55 * np.clip(n @ light, 0, 1)
    canvas = np.full(image.shape, 255, np.uint8)
    pts = np.round(uv[f] * 4).astype(np.int32)
    pal = np.array([colours[m] for m in MATERIALS]) * 255
    for i in np.argsort(depth[f].mean(axis=1)):
        if n[i, 2] <= 0:
            continue
        c = np.clip(pal[labels[i]] * shade[i], 0, 255)
        cv2.fillPoly(canvas, [pts[i]], tuple(int(x) for x in c), lineType=cv2.LINE_8, shift=2)
    Image.fromarray(np.concatenate([image, canvas], axis=1)).save(path)


def main():
    ref_path, out_dir, target = Path(sys.argv[1]), Path(sys.argv[2]), int(sys.argv[3])
    meshes = [Path(p) for p in sys.argv[4:]]
    out_dir.mkdir(parents=True, exist_ok=True)
    image, silhouette, ref_labels, colours = reference(ref_path)
    pal = (np.array([colours[m] for m in MATERIALS]) * 255).astype(np.uint8)
    vis = np.where(ref_labels[..., None] >= 0, pal[ref_labels.clip(0)], 255).astype(np.uint8)
    Image.fromarray(np.concatenate([image, vis], axis=1)).save(out_dir / "reference_materiaux.png")
    print("colours", json.dumps({k: [round(x, 3) for x in c] for k, c in colours.items()}), flush=True)

    results = []
    for path in meshes:
        start = time.time()
        v, f = load(path, WORK_FACES)
        v_small, f_small = simplify(v, f, ALIGN_FACES)  # same frame: the camera carries over
        cam, sil = find_camera(v_small, f_small, silhouette)
        labels, agree, sym_err, normal, offset = label_mesh(cam, v, f, ref_labels)
        score = 0.5 * sil + 0.5 * agree
        print(f"{path.name}: silhouette {sil:.3f}, colours {agree:.3f}, symmetry {sym_err:.4f}, score {score:.3f}, "
              f"camera {np.round(cam.p, 3).tolist()} mirror {cam.mirror}, {time.time() - start:.0f} s", flush=True)
        preview_labels(out_dir / f"{path.stem}_vue.png", image, cam, v, f, labels, colours)
        np.savez_compressed(out_dir / f"{path.stem}_labels.npz", v=v, f=f, labels=labels, normal=normal, offset=offset,
                            cam=cam.p, mirror=cam.mirror)
        results.append((score, path.stem))
    results.sort(reverse=True)
    best = results[0][1]
    print("best", best, flush=True)
    data = np.load(out_dir / f"{best}_labels.npz")
    v, f, labels = data["v"], data["f"], data["labels"]
    v2, f2, l2 = decimate_by_material(v, f, labels, target)
    procedural_length = 0.0
    try:
        sys.path.insert(0, str(Path(__file__).parent))
        import pistol_model
        pv = np.array(pistol_model.build().vertices)
        procedural_length = float(np.ptp(pv[:, 2]))
    except Exception as e:
        print("procedural model unavailable:", e)
    length = procedural_length or 0.5
    q = game_frame(v2, f2, l2, data["normal"], float(data["offset"]), length)
    normals = corner_normals(q, f2)
    write_obj(out_dir / "modele", q, f2, l2, normals, colours)
    centres = q[f2].mean(axis=1)
    cork = l2 == MATERIALS.index("cork")
    wood = l2 == MATERIALS.index("wood")
    muzzle = [0.0, float(centres[cork, 1].mean()), float(q[np.unique(f2[cork]), 2].max())] if cork.any() else None
    grip = [0.0, float(centres[wood, 1].mean()), float(centres[wood, 2].mean())] if wood.any() else None
    info = {"best": best, "faces": int(len(f2)), "vertices": int(len(q)), "length": length, "muzzle": muzzle,
            "grip": grip, "scores": results, "colours": colours}
    (out_dir / "modele" / "info.json").write_text(json.dumps(info, indent=2))
    print(json.dumps(info), flush=True)


if __name__ == "__main__":
    main()
