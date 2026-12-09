"""Grey clay renders of the pistol mesh from many angles, with their exact cameras, for repainting by Qwen.

The OBJ is in the game frame (barrel +Z, up +Y, symmetry plane X = 0) and is imported without axis conversion, so
Blender's world coordinates are the game frame. Writes <out_dir>/clay_<view>.png (transparent background),
cameras.json (camera matrix, orthographic size, resolution) and mesh.npz (the mesh exactly as Blender has it).

Run with the Blender module environment:
  D:\\IA\\blender-env\\Scripts\\python.exe pistol_clay_views.py <clay.obj> <out_dir>
"""
import json
import math
import sys
from pathlib import Path

import bpy
import numpy as np
from mathutils import Matrix, Vector

RES = 1024
# name, azimuth, elevation. Azimuth 0: the side where the barrel points to the right of the picture; 90: the muzzle.
VIEWS = [
    ("cote_droit", 0, 5), ("trois_quarts", 32, 14), ("avant", 75, 10), ("cote_gauche", 180, 5),
    ("trois_quarts_gauche", 148, 14), ("arriere_droit", -40, 20), ("arriere_gauche", 220, 20),
    ("dessus", 20, 68), ("dessous", 160, -60), ("arriere", -95, 12),
]


def setup():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    for engine in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
        try:
            scene.render.engine = engine
            break
        except TypeError:
            continue
    scene.render.resolution_x = scene.render.resolution_y = RES
    scene.render.film_transparent = True
    scene.view_settings.view_transform = "Standard"
    world = bpy.data.worlds.new("w")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (1, 1, 1, 1)
    world.node_tree.nodes["Background"].inputs[1].default_value = 0.3
    scene.world = world
    return scene


def look_at(location, target, up=Vector((0, 1, 0))):
    forward = (target - location).normalized()
    if abs(forward.dot(up)) > 0.98:
        up = Vector((0, 0, 1))
    right = forward.cross(up).normalized()
    true_up = right.cross(forward)
    rot = Matrix((right, true_up, -forward)).transposed()
    m = rot.to_4x4()
    m.translation = location
    return m


def main():
    obj_path, out = Path(sys.argv[1]), Path(sys.argv[2])
    out.mkdir(parents=True, exist_ok=True)
    scene = setup()
    bpy.ops.wm.obj_import(filepath=str(obj_path), forward_axis="Y", up_axis="Z")
    obj = [o for o in scene.objects if o.type == "MESH"][0]
    mesh = obj.data
    mesh.polygons.foreach_set("use_smooth", [True] * len(mesh.polygons))
    mat = bpy.data.materials.new("clay")
    mat.use_nodes = True
    bsdf = mat.node_tree.nodes["Principled BSDF"]
    bsdf.inputs["Base Color"].default_value = (0.5, 0.5, 0.5, 1)
    bsdf.inputs["Roughness"].default_value = 0.55
    obj.data.materials.clear()
    obj.data.materials.append(mat)

    world_m = np.array(obj.matrix_world)
    verts = np.array([v.co for v in mesh.vertices])
    verts = verts @ world_m[:3, :3].T + world_m[:3, 3]
    faces = np.array([list(p.vertices) for p in mesh.polygons])
    np.savez(out / "mesh.npz", v=verts, f=faces)

    centre = Vector(((verts.min(0) + verts.max(0)) / 2).tolist())
    size = float(np.ptp(verts, axis=0).max())
    cameras = []
    for name, az, el in VIEWS:
        a, e = math.radians(az), math.radians(el)
        direction = Vector((-math.cos(e) * math.cos(a), math.sin(e), math.cos(e) * math.sin(a)))
        location = centre + direction * size * 4
        cam_data = bpy.data.cameras.new(name)
        cam_data.type = "ORTHO"
        cam_data.ortho_scale = size * 1.2
        cam_data.clip_end = size * 10
        cam = bpy.data.objects.new(name, cam_data)
        scene.collection.objects.link(cam)
        cam.matrix_world = look_at(location, centre)
        # Key light from the camera's upper left, so every view is lit the same way.
        sun = bpy.data.objects.new("sun_" + name, bpy.data.lights.new("sun_" + name, "SUN"))
        sun.data.energy = 3.4
        key = (direction + Vector(cam.matrix_world.col[0][:3]) * -0.6 + Vector(cam.matrix_world.col[1][:3]) * 0.8)
        sun.matrix_world = look_at(centre + key.normalized() * size * 3, centre)
        scene.collection.objects.link(sun)
        scene.camera = cam
        scene.render.filepath = str(out / f"clay_{name}.png")
        bpy.ops.render.render(write_still=True)
        bpy.data.objects.remove(sun)
        cameras.append({"name": name, "matrix": [list(r) for r in cam.matrix_world], "ortho_scale": cam_data.ortho_scale,
                        "res": RES})
    (out / "cameras.json").write_text(json.dumps(cameras, indent=1))
    print("CLAY DONE", len(cameras))


if __name__ == "__main__":
    main()
