"""Paints a TripoSG pistol after the reference by repainting renders of the mesh itself (no guessing from one view).

Projecting the single reference onto the mesh puts colours in the wrong places wherever the generated shape differs
from the drawing. Here the reference only tells Qwen-Image-Edit what the pistol looks like: Qwen repaints grey clay
renders of the mesh, taken from ten angles with known cameras, so every coloured picture lines up with the geometry.
The pictures are cut into materials and voted onto the faces (with the mirror side and crease-aware smoothing of
pistol_hq.py), then the model is written for the game.

Stages (one GPU job at a time):
  prepare  TripoSG env   pick the candidate that best fits the reference silhouette, smooth it, put it in the
                         game frame (barrel +Z, up +Y, symmetry X = 0) -> <work>/clay.obj
  (clay)   Blender env   pistol_clay_views.py <work>/clay.obj <work>/vues
  paint    any Python    Qwen-Image-Edit repaints every clay view after the reference -> <work>/vues/peint_*.png
  label    TripoSG env   materials on the faces, simplified model -> <work>/modele_<series>_l<smoothing>_d<diffusion>/pistol.obj/.mtl + info.json

  python pistol_paint.py prepare <reference.png> <work> <mesh.ply> [...] [--score-only]
  python pistol_paint.py paint <reference.png> <work> [seed] [ref|texte] [denoise]
  python pistol_paint.py label <reference.png> <work> <faces> [series[,series...]] [smoothing] [diffusion steps]
"""
import json
import math
import shutil
import sys
import time
from pathlib import Path

import numpy as np

TOOLS = Path(__file__).resolve().parent
sys.path.insert(0, str(TOOLS))

PROMPT = ("Repaint the 3D model of Picture 1 with the exact colours and materials of the toy pistol in Picture 2: "
          "glossy orange painted body and barrel, polished brass rings, brass end caps, brass trigger guard and brass "
          "grip base, a green translucent glass tank on top, a brown wooden grip made of vertical planks with two bands "
          "of beige rope, a brown cork in the muzzle, small black metal parts. Keep exactly the same shape, silhouette, "
          "pose, size and camera angle as Picture 1; do not move, add or remove any part. Soft even studio lighting, "
          "pure white background.")
# Without the reference picture: the parts are named where they are on the grey model, so Qwen only colours it.
PROMPT_TEXT = ("Paint this grey 3D model of a cartoon toy pistol, keeping exactly its shape, outline, position and camera "
               "angle: the box-shaped body and the long barrel are glossy orange paint; the cylinder lying on top of the "
               "body is a green translucent glass tank and its two end caps are polished brass; on the barrel, the ring "
               "next to the body is brass and the twisted band further along is beige rope; the big ring at the end of "
               "the barrel and the small sight on top of it are brass; the plug sticking out of the end ring is a brown "
               "cork; the grip is brown wood made of vertical planks, its raised bands are beige rope and its bottom rim "
               "is brass; the trigger guard is brass; the trigger, the hammer at the back and the small lever on top are "
               "black metal. Stylised cartoon video game item, soft even lighting, pure white background.")


# ---------------------------------------------------------------- prepare

def prepare(ref, work, meshes):
    import pymeshlab
    import trimesh
    import pistol_hq as H

    work.mkdir(parents=True, exist_ok=True)
    image, silhouette, ref_labels, colours = H.reference(ref)
    # Scores are kept, so candidates generated later can be added without redoing the others.
    cache_path = work / "silhouettes.json"
    cache = json.loads(cache_path.read_text()) if cache_path.exists() else {}
    for path in meshes:
        if str(path) in cache:
            print(f"{path.name}: silhouette {cache[str(path)]['iou']:.3f} (already measured)", flush=True)
            continue
        t0 = time.time()
        v, f = H.load(path, H.WORK_FACES)
        vs, fs = H.simplify(v, f, H.ALIGN_FACES)
        cam, sil = H.find_camera(vs, fs, silhouette)
        print(f"{path.name}: silhouette {sil:.3f} ({time.time() - t0:.0f} s)", flush=True)
        H.preview_labels(work / f"{path.stem}_silhouette.png", image, cam, vs, fs, np.zeros(len(fs), int), colours)
        cache[str(path)] = {"iou": float(sil), "camera": cam.p.tolist(), "mirror": cam.mirror}
        cache_path.write_text(json.dumps(cache, indent=1))
    if len(sys.argv) > 1 and sys.argv[-1] == "--score-only":
        return
    best_path = max((p for p in meshes if str(p) in cache), key=lambda p: cache[str(p)]["iou"])
    entry = cache[str(best_path)]
    path, sil = best_path, entry["iou"]
    v, f = H.load(path, H.WORK_FACES)
    cam = H.Camera(*entry["camera"], entry["mirror"])
    print(f"kept {path.name} (silhouette {sil:.3f})", flush=True)

    # TripoSG surfaces carry a fine ripple: Taubin smoothing removes it without shrinking the parts.
    ms = pymeshlab.MeshSet()
    ms.add_mesh(pymeshlab.Mesh(vertex_matrix=v, face_matrix=f.astype(np.int32)))
    ms.apply_coord_taubin_smoothing(lambda_=0.5, mu=-0.53, stepsmoothnum=10)
    m = ms.current_mesh()
    v, f = m.vertex_matrix().astype(np.float64), m.face_matrix().astype(np.int64)
    if trimesh.Trimesh(v, f, process=False).volume < 0:
        f = f[:, ::-1].copy()

    # Game frame from the symmetry plane and the reference camera (the barrel points to the right of the drawing).
    normal, offset, sym_err = H.symmetry_plane(v, f)
    rot = H.rotation(*cam.p[:3])
    right, up = cam.mirror * rot[0], rot[1]
    x_axis = normal / np.linalg.norm(normal)
    z_axis = right - (right @ x_axis) * x_axis
    z_axis /= np.linalg.norm(z_axis)
    y_axis = np.cross(z_axis, x_axis)
    if y_axis @ up < 0:
        x_axis, y_axis = -x_axis, -y_axis
    q = (v - normal / np.linalg.norm(normal) * offset) @ np.stack([x_axis, y_axis, z_axis]).T
    q[:, 1:] -= (q[:, 1:].min(axis=0) + q[:, 1:].max(axis=0)) / 2
    import pistol_model
    length = float(np.ptp(np.array(pistol_model.build().vertices)[:, 2]))
    q *= length / np.ptp(q[:, 2])
    lines = [f"v {a:.6f} {b:.6f} {c:.6f}" for a, b, c in q] + [f"f {a} {b} {c}" for a, b, c in f + 1]
    (work / "clay.obj").write_text("\n".join(lines) + "\n", encoding="ascii")
    info = {"mesh": str(path), "silhouette": sil, "symmetry_error": sym_err, "length": length,
            "colours": colours}
    (work / "prepare.json").write_text(json.dumps(info, indent=1))
    print(json.dumps(info), flush=True)


# ---------------------------------------------------------------- paint

def paint(ref, work, seed=7, mode="ref", denoise=1.0):
    """mode "ref": the reference is given to Qwen as a second picture; "texte": only the named parts.
    denoise < 1 starts from the grey render itself, which keeps the parts where they are."""
    from PIL import Image
    import pistol_style_refs as Q

    prefix = {"ref": "peint", "texte": "peintT"}[mode] + ("" if denoise >= 1 else f"{int(denoise * 100)}")

    views = work / "vues"
    cameras = json.loads((views / "cameras.json").read_text())
    Q.ensure_comfy(work)
    shutil.copy(ref, Q.COMFY_IN / "pv_reference.png")
    for cam in cameras:
        name = cam["name"]
        target = views / f"{prefix}_{name}.png"
        if target.exists():
            continue
        clay = Image.open(views / f"clay_{name}.png").convert("RGBA")
        white = Image.new("RGBA", clay.size, (255, 255, 255, 255))
        white.alpha_composite(clay)
        white.convert("RGB").save(Q.COMFY_IN / f"pv_clay_{name}.png")
        files = Q.run(edit_two("pv_clay_" + name + ".png", "pv_reference.png" if mode == "ref" else None,
                               PROMPT if mode == "ref" else PROMPT_TEXT, f"peak_versus/{prefix}_{name}", seed, denoise=denoise),
                      f"{prefix} {name}")
        if files:
            shutil.copy(files[0], target)
    Q.free()


def edit_two(image1, image2, text, prefix, seed, size=1024, denoise=1.0):
    """Qwen-Image-Edit 2511 (lightning, 4 steps) with the picture to repaint and, if given, the reference."""
    g = {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": "qwen_image_edit_2511_lightning_4steps.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": "qwen_2.5_vl_7b_fp8_scaled.safetensors", "type": "qwen_image"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "qwen_image_vae.safetensors"}},
        "4": {"class_type": "ModelSamplingAuraFlow", "inputs": {"model": ["1", 0], "shift": 3.1}},
        "5": {"class_type": "LoadImage", "inputs": {"image": image1}},
        "6": {"class_type": "ImageScale", "inputs": {"image": ["5", 0], "upscale_method": "lanczos", "width": size, "height": size, "crop": "center"}},
        "15": {"class_type": "LoadImage", "inputs": {"image": image2}},
        "16": {"class_type": "ImageScale", "inputs": {"image": ["15", 0], "upscale_method": "lanczos", "width": size, "height": size, "crop": "center"}},
        "7": {"class_type": "TextEncodeQwenImageEditPlus", "inputs": {"clip": ["2", 0], "prompt": text, "vae": ["3", 0], "image1": ["6", 0], "image2": ["16", 0]}},
        "8": {"class_type": "TextEncodeQwenImageEditPlus", "inputs": {"clip": ["2", 0], "prompt": "", "vae": ["3", 0], "image1": ["6", 0], "image2": ["16", 0]}},
        "9": {"class_type": "FluxKontextMultiReferenceLatentMethod", "inputs": {"conditioning": ["7", 0], "reference_latents_method": "index_timestep_zero"}},
        "10": {"class_type": "FluxKontextMultiReferenceLatentMethod", "inputs": {"conditioning": ["8", 0], "reference_latents_method": "index_timestep_zero"}},
        "11": {"class_type": "EmptySD3LatentImage", "inputs": {"width": size, "height": size, "batch_size": 1}},
        "12": {"class_type": "KSampler", "inputs": {"model": ["4", 0], "seed": seed, "steps": 4, "cfg": 1.0, "sampler_name": "euler",
                                                    "scheduler": "simple", "positive": ["9", 0], "negative": ["10", 0], "latent_image": ["11", 0], "denoise": 1.0}},
        "13": {"class_type": "VAEDecode", "inputs": {"samples": ["12", 0], "vae": ["3", 0]}},
        "14": {"class_type": "SaveImage", "inputs": {"images": ["13", 0], "filename_prefix": prefix}},
    }
    if image2 is None:
        for k in ("15", "16"):
            del g[k]
        for k in ("7", "8"):
            del g[k]["inputs"]["image2"]
    if denoise < 1:
        g["11"] = {"class_type": "VAEEncode", "inputs": {"pixels": ["6", 0], "vae": ["3", 0]}}
        g["12"]["inputs"]["denoise"] = denoise
    return g


# ---------------------------------------------------------------- label

def project(cam, v):
    m = np.array(cam["matrix"])
    inv = np.linalg.inv(m)
    c = v @ inv[:3, :3].T + inv[:3, 3]
    res, scale = cam["res"], cam["ortho_scale"]
    u = (c[:, 0] / scale + 0.5) * res
    w = (0.5 - c[:, 1] / scale) * res
    return np.stack([u, w], axis=1), c


def face_buffer(cam, v, f):
    import cv2
    uv, c = project(cam, v)
    n = np.cross(c[f[:, 1]] - c[f[:, 0]], c[f[:, 2]] - c[f[:, 0]])
    n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-12
    facing = n[:, 2]
    res = cam["res"]
    buf = np.zeros((res, res, 3), np.uint8)
    pts = np.round(uv[f] * 4).astype(np.int32)
    for i in np.argsort(c[f, 2].mean(axis=1)):
        if facing[i] <= 0.02:
            continue
        k = int(i) + 1
        cv2.fillPoly(buf, [pts[i]], (k & 255, (k >> 8) & 255, (k >> 16) & 255), lineType=cv2.LINE_8, shift=2)
    ids = buf[..., 0].astype(np.int64) | (buf[..., 1].astype(np.int64) << 8) | (buf[..., 2].astype(np.int64) << 16)
    return ids - 1, facing


def classify(image):
    """Material family of every pixel of a painted view (brown = wood or cork, decided on the mesh), -1 = none."""
    import cv2
    from scipy.spatial import cKDTree
    import pistol_hq as H

    ref = np.array(H_reference_image())
    family = {"orange": 0, "brass": 1, "green": 2, "wood": 3, "rope": 4, "cork": 3, "dark": 6}
    feats, owners = [], []
    for name, points in H.SAMPLES.items():
        for x, y in points:
            patch = ref[y - 3:y + 4, x - 3:x + 4].reshape(-1, 3)
            feats.append(H.lab_features(patch))
            owners += [family[name]] * len(patch)
    tree = cKDTree(np.concatenate(feats))
    owners = np.array(owners)
    h, w, _ = image.shape
    solid = image.min(axis=2) < 236
    ys, xs = np.nonzero(solid)
    pf = H.lab_features(image[ys, xs])
    _, nearest = tree.query(pf, k=7)
    votes = owners[nearest]
    counts = np.zeros((len(votes), 7), int)
    for j in range(votes.shape[1]):
        counts[np.arange(len(votes)), votes[:, j]] += 1
    chosen = counts.argmax(axis=1)
    lightness, chroma = pf[:, 0] * 2, np.hypot(pf[:, 1], pf[:, 2])
    chosen[(lightness > 86) & (chroma < 16)] = -1  # shine
    labels = np.full((h, w), -1, int)
    labels[ys, xs] = chosen
    return labels, solid


_REF = {}


def H_reference_image():
    return _REF["image"]


def align_to(painted_mask, clay_mask):
    """Similarity warp that puts Qwen's picture back on the clay render (Qwen may shift or rescale a little)."""
    import cv2
    a = cv2.GaussianBlur(clay_mask.astype(np.float32), (0, 0), 3)
    b = cv2.GaussianBlur(painted_mask.astype(np.float32), (0, 0), 3)
    warp = np.eye(2, 3, dtype=np.float32)
    try:
        _, warp = cv2.findTransformECC(a, b, warp, cv2.MOTION_AFFINE,
                                       (cv2.TERM_CRITERIA_EPS | cv2.TERM_CRITERIA_COUNT, 200, 1e-6), None, 5)
    except cv2.error:
        pass
    return warp


def label(ref, work, target, prefix="peint", lam=1.0, diffusion=40):
    """prefix: one or more painted series, separated by commas (their votes add up)."""
    prefixes = prefix.split(",")
    import cv2
    from PIL import Image
    import pistol_hq as H

    _REF["image"] = Image.open(ref).convert("RGB")
    views = work / "vues"
    cameras = json.loads((views / "cameras.json").read_text())
    data = np.load(views / "mesh.npz")
    v, f = data["v"].astype(np.float64), data["f"].astype(np.int64)
    colours = json.loads((work / "prepare.json").read_text())["colours"]
    n_fam = 7
    acc = np.zeros((len(f), n_fam))
    seen = np.zeros(len(f))
    report = []
    debug = []
    for cam, series in [(c, p) for p in prefixes for c in cameras]:
        name = cam["name"]
        painted_path = views / f"{series}_{name}.png"
        if not painted_path.exists():
            continue
        painted = np.array(Image.open(painted_path).convert("RGB").resize((cam["res"], cam["res"])))
        clay = np.array(Image.open(views / f"clay_{name}.png").convert("RGBA"))
        clay_mask = clay[..., 3] > 128
        pix_labels, painted_mask = classify(painted)
        warp = align_to(painted_mask, clay_mask)
        size = (cam["res"], cam["res"])
        pix_labels = cv2.warpAffine(pix_labels.astype(np.float32), warp, size, flags=cv2.INTER_NEAREST | cv2.WARP_INVERSE_MAP,
                                    borderValue=-1).astype(int)
        warped_mask = cv2.warpAffine(painted_mask.astype(np.uint8), warp, size, flags=cv2.INTER_NEAREST | cv2.WARP_INVERSE_MAP) > 0
        overlap = H.iou(warped_mask, clay_mask)
        ids, facing = face_buffer(cam, v, f)
        ok = (ids >= 0) & (pix_labels >= 0)
        # A view counts less when Qwen changed the outline; grazing faces count less than faces seen square on.
        weight = np.clip((overlap - 0.75) / 0.2, 0.05, 1.0)
        w_face = np.clip((facing - 0.1) / 0.5, 0, 1) * weight
        np.add.at(acc, (ids[ok], pix_labels[ok]), w_face[ids[ok]])
        np.add.at(seen, ids[ok], w_face[ids[ok]])
        report.append((f"{series}_{name}", round(float(overlap), 3)))
        print(f"{series} {name}: outline overlap {overlap:.3f}", flush=True)
        debug.append((name, pix_labels))

    prob = (acc + 0.05) / (acc.sum(axis=1, keepdims=True) + 0.05 * n_fam)
    pixels = seen
    conf = np.clip(pixels / 3.0, 0, 1)
    normal, offset = np.array([1.0, 0.0, 0.0]), 0.0  # the game frame's symmetry plane
    fam = H.solve_labels(v, f, prob, conf, normal, offset, lam=lam, diffusion=diffusion)

    # Brown is cork near the muzzle and wood elsewhere; anything rope-coloured right at the muzzle is cork too.
    centres = v[f].mean(axis=1)
    length = np.ptp(v[:, 2])
    near_muzzle = centres[:, 2] > v[:, 2].max() - 0.16 * length
    mats = fam.copy()
    mats[(fam == 3) & near_muzzle] = H.MATERIALS.index("cork")
    mats[(fam == 4) & near_muzzle] = H.MATERIALS.index("cork")
    pairs = H.adjacency(v, f)[1]
    mats = H.remove_islands(mats, v, f, pairs, len(H.MATERIALS))

    v2, f2, l2 = H.decimate_by_material(v, f, mats, target)
    normals = H.corner_normals(v2, f2)
    out_model = work / f"modele_{prefix.replace(',', '+')}_l{lam:g}_d{diffusion}"
    H.write_obj(out_model, v2, f2, l2, normals, colours)
    c2 = v2[f2].mean(axis=1)
    cork, wood = l2 == H.MATERIALS.index("cork"), l2 == H.MATERIALS.index("wood")
    muzzle = [0.0, float(c2[cork, 1].mean()), float(v2[np.unique(f2[cork]), 2].max())] if cork.any() else None
    grip = [0.0, float(c2[wood, 1].mean()), float(c2[wood, 2].mean())] if wood.any() else None
    info = {"faces": int(len(f2)), "vertices": int(len(v2)), "muzzle": muzzle, "grip": grip, "views": report,
            "materials": {m: int((l2 == i).sum()) for i, m in enumerate(H.MATERIALS)}}
    (out_model / "info.json").write_text(json.dumps(info, indent=1))
    print(json.dumps(info), flush=True)

    # Control picture: what the faces got, seen from every view, beside Qwen's picture.
    pal = (np.array([colours[m] for m in H.MATERIALS]) * 255).astype(np.uint8)
    rows = []
    for cam in cameras[:6]:
        name = cam["name"]
        if not (views / f"{prefixes[0]}_{name}.png").exists():
            continue
        ids, _ = face_buffer(cam, v2, f2)
        out = np.full((cam["res"], cam["res"], 3), 255, np.uint8)
        out[ids >= 0] = pal[l2[ids[ids >= 0]]]
        painted = np.array(Image.open(views / f"{prefixes[0]}_{name}.png").convert("RGB").resize((cam["res"], cam["res"])))
        rows.append(np.concatenate([painted, out], axis=1)[::2, ::2])
    if rows:
        Image.fromarray(np.concatenate(rows, axis=0)).save(work / f"controle_{prefix.replace(',', '+')}.png")


def main():
    stage = sys.argv[1]
    if stage == "prepare":
        prepare(Path(sys.argv[2]), Path(sys.argv[3]), [Path(p) for p in sys.argv[4:] if not p.startswith("--")])
    elif stage == "paint":
        paint(Path(sys.argv[2]), Path(sys.argv[3]), int(sys.argv[4]) if len(sys.argv) > 4 else 7,
              sys.argv[5] if len(sys.argv) > 5 else "ref", float(sys.argv[6]) if len(sys.argv) > 6 else 1.0)
    elif stage == "label":
        label(Path(sys.argv[2]), Path(sys.argv[3]), int(sys.argv[4]), sys.argv[5] if len(sys.argv) > 5 else "peint",
              float(sys.argv[6]) if len(sys.argv) > 6 else 1.0, int(sys.argv[7]) if len(sys.argv) > 7 else 40)
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
