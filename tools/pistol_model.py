"""PEAK Versus prank pistol: generates the 3D model (OBJ + MTL) and preview renders.

A chunky, toy-like scout pistol in PEAK's spirit: orange body, wooden grip wrapped with rope, short brass-ringed
barrel with a cork stuck in the muzzle, and a green glue tank on top (the gun fires corks or glue).
Unity convention: +Z forward (barrel), +Y up, +X right. Units are meters; the mod rescales it in game.

Usage: python pistol_model.py <out_dir> [preview_dir]
"""
import math
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

MATERIALS = {
    "body": (0.86, 0.36, 0.14),
    "wood": (0.52, 0.32, 0.17),
    "rope": (0.84, 0.74, 0.52),
    "brass": (0.86, 0.66, 0.26),
    "cork": (0.80, 0.62, 0.40),
    "glue": (0.52, 0.86, 0.24),
    "dark": (0.18, 0.16, 0.15),
}


class Mesh:
    def __init__(self):
        self.vertices = []   # (x, y, z)
        self.normals = []    # (x, y, z)
        self.faces = []      # (material, [(v, n), (v, n), (v, n)])

    def add(self, material, positions, triangles, smooth_normals=None, transform=None):
        """Adds a part. triangles index into positions; smooth_normals (optional) per position, else flat."""
        positions = np.asarray(positions, dtype=float)
        normals = None if smooth_normals is None else np.asarray(smooth_normals, dtype=float)
        if transform is not None:
            rotation, translation = transform
            positions = positions @ rotation.T + translation
            if normals is not None:
                normals = normals @ rotation.T
        base_v = len(self.vertices)
        self.vertices.extend(map(tuple, positions))
        for a, b, c in triangles:
            if normals is None:
                n = np.cross(positions[b] - positions[a], positions[c] - positions[a])
                length = np.linalg.norm(n)
                n = n / length if length > 1e-12 else np.array([0.0, 1.0, 0.0])
                idx = len(self.normals)
                self.normals.append(tuple(n))
                self.faces.append((material, [(base_v + a, idx), (base_v + b, idx), (base_v + c, idx)]))
            else:
                ids = []
                for p in (a, b, c):
                    n = normals[p] / max(np.linalg.norm(normals[p]), 1e-12)
                    self.normals.append(tuple(n))
                    ids.append((base_v + p, len(self.normals) - 1))
                self.faces.append((material, ids))


def rot_x(deg):
    r = math.radians(deg)
    return np.array([[1, 0, 0], [0, math.cos(r), -math.sin(r)], [0, math.sin(r), math.cos(r)]])


def rot_y(deg):
    r = math.radians(deg)
    return np.array([[math.cos(r), 0, math.sin(r)], [0, 1, 0], [-math.sin(r), 0, math.cos(r)]])


IDENTITY = np.eye(3)


def cylinder_z(mesh, material, r0, r1, z0, z1, sides=10, center=(0.0, 0.0), caps=True, rotation=IDENTITY, offset=(0, 0, 0)):
    """Frustum along +Z (radius r0 at z0, r1 at z1), smooth sides, flat caps."""
    cx, cy = center
    ring0, ring1, side_n = [], [], []
    slope = (r0 - r1) / max(z1 - z0, 1e-9)
    for i in range(sides):
        a = 2 * math.pi * i / sides
        ca, sa = math.cos(a), math.sin(a)
        ring0.append((cx + r0 * ca, cy + r0 * sa, z0))
        ring1.append((cx + r1 * ca, cy + r1 * sa, z1))
        side_n.append((ca, sa, slope))
    positions = ring0 + ring1
    tris = []
    for i in range(sides):
        j = (i + 1) % sides
        tris += [(i, j, sides + j), (i, sides + j, sides + i)]
    transform = (rotation, np.asarray(offset, dtype=float))
    mesh.add(material, positions, tris, smooth_normals=side_n + side_n, transform=transform)
    if caps:
        for ring, z, flip in ((ring0, z0, True), (ring1, z1, False)):
            pts = ring + [(cx, cy, z)]
            c = len(ring)
            cap = [(c, (i + 1) % c, i) if flip else (c, i, (i + 1) % c) for i in range(c)]
            mesh.add(material, pts, cap, transform=transform)


def rounded_prism(mesh, material, width, height, length, radius, steps=3, rotation=IDENTITY, offset=(0, 0, 0)):
    """Box with rounded edges along its length (+Z), centered on the origin: the toy-like body shape."""
    w, h = width / 2 - radius, height / 2 - radius
    outline, normals = [], []
    for cx, cy, start in ((w, h, 0), (-w, h, 90), (-w, -h, 180), (w, -h, 270)):
        for s in range(steps + 1):
            a = math.radians(start + 90 * s / steps)
            outline.append((cx + radius * math.cos(a), cy + radius * math.sin(a)))
            normals.append((math.cos(a), math.sin(a)))
    n = len(outline)
    z0, z1 = -length / 2, length / 2
    positions = [(x, y, z0) for x, y in outline] + [(x, y, z1) for x, y in outline]
    side_n = [(nx, ny, 0) for nx, ny in normals] * 2
    tris = []
    for i in range(n):
        j = (i + 1) % n
        tris += [(i, n + j, j), (i, n + i, n + j)]
    transform = (rotation, np.asarray(offset, dtype=float))
    mesh.add(material, positions, tris, smooth_normals=side_n, transform=transform)
    for z, flip in ((z0, True), (z1, False)):
        pts = [(x, y, z) for x, y in outline] + [(0, 0, z)]
        cap = [(n, i, (i + 1) % n) if flip else (n, (i + 1) % n, i) for i in range(n)]
        mesh.add(material, pts, cap, transform=transform)


def box(mesh, material, size, rotation=IDENTITY, offset=(0, 0, 0)):
    sx, sy, sz = (s / 2 for s in size)
    p = [(-sx, -sy, -sz), (sx, -sy, -sz), (sx, sy, -sz), (-sx, sy, -sz), (-sx, -sy, sz), (sx, -sy, sz), (sx, sy, sz), (-sx, sy, sz)]
    tris = [(0, 2, 1), (0, 3, 2), (4, 5, 6), (4, 6, 7), (0, 1, 5), (0, 5, 4), (3, 6, 2), (3, 7, 6), (1, 2, 6), (1, 6, 5), (0, 7, 3), (0, 4, 7)]
    mesh.add(material, p, tris, transform=(rotation, np.asarray(offset, dtype=float)))


def build():
    m = Mesh()
    # Body: chunky rounded block.
    rounded_prism(m, "body", 0.075, 0.095, 0.17, 0.025, offset=(0, 0.06, 0.0))
    # Barrel, a ring at the base and a fat brass ring at the muzzle.
    cylinder_z(m, "body", 0.042, 0.042, 0.06, 0.29, sides=12, center=(0, 0.075))
    cylinder_z(m, "brass", 0.05, 0.05, 0.07, 0.095, sides=12, center=(0, 0.075))
    cylinder_z(m, "brass", 0.056, 0.052, 0.275, 0.31, sides=12, center=(0, 0.075))
    # The cork stuck in the muzzle.
    cylinder_z(m, "cork", 0.034, 0.039, 0.30, 0.345, sides=10, center=(0, 0.075))
    # Front sight.
    box(m, "brass", (0.012, 0.022, 0.03), offset=(0, 0.125, 0.25))
    # Glue tank lying on top, with brass end caps and a little nozzle feeding the barrel.
    cylinder_z(m, "glue", 0.03, 0.03, -0.055, 0.06, sides=12, center=(0, 0.135))
    cylinder_z(m, "brass", 0.033, 0.033, -0.07, -0.05, sides=12, center=(0, 0.135))
    cylinder_z(m, "brass", 0.033, 0.026, 0.055, 0.08, sides=12, center=(0, 0.135))
    cylinder_z(m, "dark", 0.008, 0.008, 0.08, 0.12, sides=6, center=(0, 0.128))
    # Hammer at the back.
    box(m, "dark", (0.022, 0.035, 0.025), rotation=rot_x(-25), offset=(0, 0.11, -0.095))
    # Grip: wooden, tilted back, rounded, with two rope bands.
    grip_rotation = rot_x(18) @ rot_x(90)
    grip_center = np.array([0.0, -0.045, -0.06])
    grip_axis = grip_rotation @ np.array([0.0, 0.0, 1.0])   # along the grip's length
    rounded_prism(m, "wood", 0.062, 0.075, 0.15, 0.022, rotation=grip_rotation, offset=grip_center)
    # Rope bands wrapped around the grip, and a brass butt cap at its end.
    for t in (-0.03, 0.025):
        rounded_prism(m, "rope", 0.068, 0.081, 0.014, 0.025, rotation=grip_rotation, offset=grip_center + grip_axis * t)
    rounded_prism(m, "brass", 0.066, 0.079, 0.012, 0.024, rotation=grip_rotation, offset=grip_center + grip_axis * 0.075)
    # Trigger guard (brass loop) and trigger.
    box(m, "brass", (0.014, 0.012, 0.085), offset=(0, -0.025, 0.02))
    box(m, "brass", (0.014, 0.05, 0.012), offset=(0, 0.0, 0.06))
    box(m, "dark", (0.01, 0.035, 0.012), rotation=rot_x(15), offset=(0, -0.002, 0.02))
    return m


def write_obj(mesh, out_dir, materials=None):
    materials = materials or MATERIALS
    out_dir.mkdir(parents=True, exist_ok=True)
    with open(out_dir / "pistol.mtl", "w", encoding="ascii") as f:
        for name, (r, g, b) in materials.items():
            f.write(f"newmtl {name}\nKd {r:.3f} {g:.3f} {b:.3f}\nKa 0 0 0\nKs 0.05 0.05 0.05\nNs 10\n\n")
    with open(out_dir / "pistol.obj", "w", encoding="ascii") as f:
        f.write("# PEAK Versus prank pistol, generated by tools/pistol_model.py\n")
        f.write("# +Z forward (barrel), +Y up, meters\nmtllib pistol.mtl\no PrankPistol\n")
        for v in mesh.vertices:
            f.write(f"v {v[0]:.5f} {v[1]:.5f} {v[2]:.5f}\n")
        for n in mesh.normals:
            f.write(f"vn {n[0]:.4f} {n[1]:.4f} {n[2]:.4f}\n")
        for material in materials:
            faces = [corners for mat, corners in mesh.faces if mat == material]
            if not faces:
                continue
            f.write(f"usemtl {material}\n")
            for corners in faces:
                f.write("f " + " ".join(f"{v + 1}//{n + 1}" for v, n in corners) + "\n")
    print(f"{len(mesh.vertices)} vertices, {len(mesh.faces)} triangles -> {out_dir / 'pistol.obj'}")


def render(mesh, path, yaw, pitch, size=900, materials=None):
    """Tiny painter's-algorithm renderer with soft lighting and outlines, for previews only."""
    verts = np.array(mesh.vertices)
    normals = np.array(mesh.normals)
    rotation = rot_x(pitch) @ rot_y(yaw)
    view = (verts - verts.mean(axis=0)) @ rotation.T
    scale = size * 0.78 / max(np.ptp(view[:, 0]), np.ptp(view[:, 1]))
    light = np.array([-0.4, 0.75, -0.55])
    light /= np.linalg.norm(light)
    polys = []
    for material, corners in mesh.faces:
        idx = [v for v, _ in corners]
        n = np.mean([normals[k] for _, k in corners], axis=0) @ rotation.T
        n /= max(np.linalg.norm(n), 1e-9)
        if n[2] > 0.05:   # facing away from the camera (camera looks down +Z)
            continue
        shade = 0.42 + 0.58 * max(0.0, float(np.dot(n, -light) * -1 if False else np.dot(n, light)))
        shade = min(1.0, shade + 0.15 * max(0.0, -n[2]))
        color = tuple(int(255 * min(1.0, c * shade)) for c in (materials or MATERIALS)[material])
        pts = [(size / 2 + view[i, 0] * scale, size / 2 - view[i, 1] * scale) for i in idx]
        polys.append((np.mean(view[idx, 2]), pts, color))
    image = Image.new("RGB", (size, size), (52, 62, 74))
    draw = ImageDraw.Draw(image)
    for _, pts, color in sorted(polys, key=lambda p: -p[0]):
        draw.polygon(pts, fill=color, outline=tuple(max(0, c - 12) for c in color))
    image.save(path)


if __name__ == "__main__":
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(".")
    model = build()
    write_obj(model, out)
    if len(sys.argv) > 2:
        preview = Path(sys.argv[2])
        preview.mkdir(parents=True, exist_ok=True)
        for name, yaw, pitch in (("side", 90, 0), ("three_quarter", 130, -18), ("front", 200, -12)):
            render(model, preview / f"pistol_{name}.png", yaw, pitch)
        print(f"previews -> {preview}")
