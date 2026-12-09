"""Bakes the pistol's texture from the views Qwen painted: flat material colours (PEAK style) carrying the painted
detail (wood planks, rope twist, cork engraving), with Qwen's lighting taken out.

Every texel of a UV atlas (xatlas) knows its point on the model. Each painted view that sees that point votes for
its material and gives its detail: the brightness of the pixel divided by the average brightness of the same
material around it (so shading and highlights cancel out, grooves and fibres stay). Texels no view sees take their
mirror image across the symmetry plane, or the material of their face. The albedo is the material colour times
the detail, more for wood, rope and cork than for paint and metal.

Run with the texture environment (xatlas):
  D:\\IA\\texture-env\\Scripts\\python.exe pistol_texture.py <work> <model_dir> <series[,series]> <out_dir> [size]
<model_dir> is a pistol_paint.py label output (pistol.obj in the game frame, one material per part).
"""
import json
import sys
from pathlib import Path

import cv2
import numpy as np
import xatlas
from PIL import Image
from scipy import ndimage
from scipy.spatial import cKDTree

TOOLS = Path(__file__).resolve().parent
sys.path.insert(0, str(TOOLS))
import pistol_hq as H  # noqa: E402
import pistol_paint as P  # noqa: E402

DETAIL = {"orange": 0.3, "brass": 0.3, "green": 0.3, "wood": 1.0, "rope": 1.0, "cork": 1.0, "dark": 0.3}
# Material colours (sRGB): the reference's medians, with the paint a little deeper, the brass a little brighter and
# the glass a little more vivid, as in the drawing.
COLOUR_FIX = {"orange": (0.84, 0.36, 0.13), "brass": (0.74, 0.57, 0.20), "green": (0.36, 0.76, 0.27)}


def clean_materials(pos, nrm, mat, n_mat, k=24, passes=2):
    """Majority of the nearby texels on the same side of the surface: removes specks and smooths borders."""
    tree = cKDTree(pos)
    _, nb = tree.query(pos, k=k)
    for _ in range(passes):
        agree = (nrm[nb] * nrm[:, None, :]).sum(axis=2) > 0.5
        counts = np.zeros((len(pos), n_mat), np.float32)
        for j in range(k):
            np.add.at(counts, (np.arange(len(pos)), mat[nb[:, j]]), agree[:, j])
        mat = counts.argmax(axis=1)
    return mat


def read_obj(path):
    v, vn, faces, corner_n, mats = [], [], [], [], []
    current = None
    names = []
    for line in Path(path).read_text().splitlines():
        parts = line.split()
        if not parts:
            continue
        if parts[0] == "v":
            v.append([float(x) for x in parts[1:4]])
        elif parts[0] == "vn":
            vn.append([float(x) for x in parts[1:4]])
        elif parts[0] == "usemtl":
            current = parts[1]
            if current not in names:
                names.append(current)
        elif parts[0] == "f":
            ids = [p.split("/") for p in parts[1:4]]
            faces.append([int(i[0]) - 1 for i in ids])
            corner_n.append([int(i[2]) - 1 for i in ids])
            mats.append(H.MATERIALS.index(current))
    return np.array(v), np.array(vn), np.array(faces), np.array(corner_n), np.array(mats)


def rasterize_uv(uv, faces, size):
    """Face index and barycentric coordinates of every texel (-1 where no face)."""
    face_id = np.full((size, size), -1, np.int64)
    bary = np.zeros((size, size, 3), np.float32)
    px = np.stack([uv[:, 0] * size, (1 - uv[:, 1]) * size], axis=1)
    for fi, tri in enumerate(faces):
        a, b, c = px[tri]
        x0, y0 = np.floor(np.minimum(np.minimum(a, b), c)).astype(int)
        x1, y1 = np.ceil(np.maximum(np.maximum(a, b), c)).astype(int)
        x0, y0 = max(x0, 0), max(y0, 0)
        x1, y1 = min(x1, size - 1), min(y1, size - 1)
        if x1 < x0 or y1 < y0:
            continue
        xs, ys = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
        det = (b[1] - c[1]) * (a[0] - c[0]) + (c[0] - b[0]) * (a[1] - c[1])
        if abs(det) < 1e-12:
            continue
        l0 = ((b[1] - c[1]) * (xs - c[0]) + (c[0] - b[0]) * (ys - c[1])) / det
        l1 = ((c[1] - a[1]) * (xs - c[0]) + (a[0] - c[0]) * (ys - c[1])) / det
        l2 = 1 - l0 - l1
        inside = (l0 >= -1e-4) & (l1 >= -1e-4) & (l2 >= -1e-4)
        yy, xx = np.nonzero(inside)
        face_id[yy + y0, xx + x0] = fi
        bary[yy + y0, xx + x0] = np.stack([l0[inside], l1[inside], l2[inside]], axis=1)
    return face_id, bary


def detail_map(image, labels):
    """Brightness of each pixel relative to the average brightness of its own material nearby."""
    lum = cv2.cvtColor(image, cv2.COLOR_RGB2LAB)[..., 0].astype(np.float32) + 1
    detail = np.ones(lum.shape, np.float32)
    for c in range(7):
        m = (labels == c).astype(np.float32)
        if m.sum() < 50:
            continue
        num = cv2.GaussianBlur(lum * m, (0, 0), 7)
        den = cv2.GaussianBlur(m, (0, 0), 7)
        base = num / np.maximum(den, 1e-3)
        sel = labels == c
        detail[sel] = lum[sel] / np.maximum(base[sel], 1)
    return np.clip(detail, 0.55, 1.3)


def dilate(img, mask, steps=12):
    img, mask = img.copy(), mask.copy()
    kernel = np.ones((3, 3), np.uint8)
    for _ in range(steps):
        grown = cv2.dilate(mask.astype(np.uint8), kernel) > 0
        ring = grown & ~mask
        if not ring.any():
            break
        acc = np.zeros(img.shape, np.float32)
        cnt = np.zeros(mask.shape, np.float32)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                shifted = np.roll(np.roll(img, dy, 0), dx, 1)
                sm = np.roll(np.roll(mask, dy, 0), dx, 1)
                acc[sm] += shifted[sm]
                cnt[sm] += 1
        img[ring] = (acc[ring] / np.maximum(cnt[ring], 1)[:, None]).astype(img.dtype)
        mask = grown
    return img


def main():
    work, model_dir, series, out = Path(sys.argv[1]), Path(sys.argv[2]), sys.argv[3].split(","), Path(sys.argv[4])
    size = int(sys.argv[5]) if len(sys.argv) > 5 else 1024
    out.mkdir(parents=True, exist_ok=True)
    P._REF["image"] = Image.open(work.parent / "refs" / "pistolet_edit.png").convert("RGB") \
        if (work.parent / "refs" / "pistolet_edit.png").exists() else None
    colours = json.loads((work / "prepare.json").read_text())["colours"]
    colours.update({k: list(c) for k, c in COLOUR_FIX.items()})

    v, vn, f, cn, mats = read_obj(model_dir / "pistol.obj")
    vmap, new_f, uv = xatlas.parametrize(v.astype(np.float32), f.astype(np.uint32))
    assert len(new_f) == len(f) and np.allclose(v[vmap][new_f], v[f]), "xatlas changed the face order"
    print(f"atlas: {len(vmap)} vertices", flush=True)
    face_id, bary = rasterize_uv(uv, new_f, size)
    covered = face_id >= 0
    fid = face_id[covered]
    b = bary[covered]
    pos = np.einsum("nk,nkd->nd", b, v[f[fid]])
    nrm = np.einsum("nk,nkd->nd", b, vn[cn[fid]])
    nrm /= np.linalg.norm(nrm, axis=1, keepdims=True) + 1e-9
    n_tex = len(fid)
    votes = np.zeros((n_tex, 7), np.float32)
    det_sum = np.zeros(n_tex, np.float32)
    w_sum = np.zeros(n_tex, np.float32)
    centres = v[f].mean(axis=1)
    edge = np.linalg.norm(v[f[:, 0]] - v[f[:, 1]], axis=1).mean()

    views = work / "vues"
    cameras = json.loads((views / "cameras.json").read_text())
    for name in series:
        for cam in cameras:
            path = views / f"{name}_{cam['name']}.png"
            if not path.exists():
                continue
            res = cam["res"]
            painted = np.array(Image.open(path).convert("RGB").resize((res, res)))
            labels, painted_mask = P.classify(painted)
            clay_mask = np.array(Image.open(views / f"clay_{cam['name']}.png").convert("RGBA"))[..., 3] > 128
            warp = P.align_to(painted_mask, clay_mask)
            warped_mask = cv2.warpAffine(painted_mask.astype(np.uint8), warp, (res, res),
                                         flags=cv2.INTER_NEAREST | cv2.WARP_INVERSE_MAP) > 0
            overlap = H.iou(warped_mask, clay_mask)
            view_w = float(np.clip((overlap - 0.75) / 0.2, 0.0, 1.0))
            if view_w <= 0:
                print(f"{name} {cam['name']}: left out (outline overlap {overlap:.2f})", flush=True)
                continue
            detail = detail_map(painted, labels)
            ids, _ = P.face_buffer(cam, v, f)
            xy, c = P.project(cam, pos)
            px = np.clip(np.round(xy).astype(int), 0, res - 1)
            seen_face = ids[px[:, 1], px[:, 0]]
            near = (seen_face >= 0) & (np.linalg.norm(centres[np.maximum(seen_face, 0)] - pos, axis=1) < 2.5 * edge)
            to_cam = np.array(cam["matrix"])[:3, 2]
            facing = nrm @ to_cam
            ok = near & (facing > 0.15)
            pxy = np.c_[xy, np.ones(len(xy))] @ warp.T  # clay picture -> painted picture
            q = np.clip(np.round(pxy).astype(int), 0, res - 1)
            lab = labels[q[:, 1], q[:, 0]]
            ok &= lab >= 0
            wgt = (facing ** 2) * view_w
            idx = np.nonzero(ok)[0]
            np.add.at(votes, (idx, lab[idx]), wgt[idx])
            dv = ndimage.map_coordinates(detail, [pxy[:, 1], pxy[:, 0]], order=1, mode="nearest")
            det_sum[idx] += dv[idx] * wgt[idx]
            w_sum[idx] += wgt[idx]
            print(f"{name} {cam['name']}: overlap {overlap:.2f}, {len(idx)} texels", flush=True)

    # Material of each texel: the views' vote, held by the face's own material.
    face_mat = mats[fid]
    family_of_mat = np.array([0, 1, 2, 3, 4, 3, 6])  # cork is brown in the pictures
    share = votes / np.maximum(votes.sum(axis=1, keepdims=True), 1e-6)
    share[np.arange(n_tex), family_of_mat[face_mat]] += 0.35
    fam = share.argmax(axis=1)
    seen = w_sum > 0.05
    detail = np.where(seen, det_sum / np.maximum(w_sum, 1e-6), 1.0)
    # Unseen texels: their mirror image.
    if (~seen).any() and seen.any():
        mirrored = pos[~seen] * np.array([-1, 1, 1])
        dist, j = cKDTree(pos[seen]).query(mirrored)
        close = dist < 2 * edge
        src = np.nonzero(seen)[0][j]
        unseen_idx = np.nonzero(~seen)[0]
        fam[unseen_idx[close]] = fam[src[close]]
        detail[unseen_idx[close]] = detail[src[close]]
        fam[unseen_idx[~close]] = family_of_mat[face_mat[unseen_idx[~close]]]
    length = np.ptp(v[:, 2])
    near_muzzle = pos[:, 2] > v[:, 2].max() - 0.16 * length
    mat = fam.copy()
    mat[(fam == 3) & ~near_muzzle] = H.MATERIALS.index("wood")
    mat[((fam == 3) | (fam == 4)) & near_muzzle] = H.MATERIALS.index("cork")
    mat[fam == 6] = H.MATERIALS.index("dark")
    mat = clean_materials(pos, nrm, mat, len(H.MATERIALS))

    palette = np.array([colours[m] for m in H.MATERIALS], np.float32)
    strength = np.array([DETAIL[m] for m in H.MATERIALS], np.float32)
    albedo = palette[mat] * (detail[:, None] ** strength[mat][:, None])
    tex = np.zeros((size, size, 3), np.float32)
    tex[covered] = np.clip(albedo, 0, 1)
    tex = dilate(tex, covered)
    Image.fromarray((tex * 255).round().astype(np.uint8)).save(out / "pistol.png", optimize=True)

    # OBJ with UVs: atlas vertices, the corner normals of the model, one textured material.
    flat_n = vn[cn].reshape(-1, 3)
    key = np.round(flat_n * 1000).astype(np.int32)
    uniq, inv = np.unique(key, axis=0, return_inverse=True)
    inv = inv.reshape(-1, 3)
    unit = uniq / np.linalg.norm(uniq, axis=1, keepdims=True).clip(1e-9)
    nv = v[vmap]
    lines = ["# PEAK Versus prank pistol, textured (tools/pistol_texture.py)", "mtllib pistol.mtl"]
    lines += [f"v {a:.5f} {b_:.5f} {c_:.5f}" for a, b_, c_ in nv]
    lines += [f"vt {a:.5f} {b_:.5f}" for a, b_ in uv]
    lines += [f"vn {a:.4f} {b_:.4f} {c_:.4f}" for a, b_, c_ in unit]
    lines.append("usemtl pistol")
    for tri, ns in zip(new_f + 1, inv + 1):
        lines.append("f " + " ".join(f"{i}/{i}/{n}" for i, n in zip(tri, ns)))
    (out / "pistol.obj").write_text("\n".join(lines) + "\n", encoding="ascii")
    (out / "pistol.mtl").write_text("newmtl pistol\nKd 1.0000 1.0000 1.0000\nmap_Kd pistol.png\n", encoding="ascii")
    shares = {m: round(float((mat == i).mean()), 3) for i, m in enumerate(H.MATERIALS)}
    print(json.dumps({"texels": int(n_tex), "seen": round(float(seen.mean()), 3), "materials": shares}), flush=True)


if __name__ == "__main__":
    main()
