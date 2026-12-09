"""Renders the pistol OBJ in Blender (smooth shading, soft light) from four angles: <out>_<view>.png.
pistol_sheet.py then lays them beside the reference (Blender's Python has no PIL).

Run with the Blender module environment:
  D:\\IA\\blender-env\\Scripts\\python.exe pistol_render.py <pistol.obj> <out.png>
"""
import math
import sys
from pathlib import Path

import bpy
from mathutils import Vector

MATERIAL_LOOK = {  # metallic, roughness
    "brass": (0.75, 0.32),
    "dark": (0.4, 0.45),
    "green": (0.0, 0.12),
    "orange": (0.0, 0.42),
}


def setup_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    for engine in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
        try:
            scene.render.engine = engine
            break
        except TypeError:
            continue
    scene.render.resolution_x = scene.render.resolution_y = 900
    scene.render.film_transparent = True
    scene.view_settings.view_transform = "Standard"
    world = bpy.data.worlds.new("w")
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (0.85, 0.87, 0.9, 1)
    world.node_tree.nodes["Background"].inputs[1].default_value = 0.6
    scene.world = world
    sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(40), math.radians(-25), math.radians(-60))
    scene.collection.objects.link(sun)
    return scene


def load(path):
    bpy.ops.wm.obj_import(filepath=str(path))
    obj = [o for o in bpy.context.scene.objects if o.type == "MESH"][0]
    for slot in obj.material_slots:
        mat = slot.material
        if mat is None or not mat.use_nodes:
            continue
        bsdf = next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
        if bsdf is None:
            continue
        name = mat.name.split(".")[0]
        # The MTL colours are sRGB (as Unity takes them); Blender reads them as linear.
        base = bsdf.inputs["Base Color"].default_value
        bsdf.inputs["Base Color"].default_value = [((c + 0.055) / 1.055) ** 2.4 for c in base[:3]] + [1.0]
        metallic, roughness = MATERIAL_LOOK.get(name, (0.0, 0.6))
        bsdf.inputs["Metallic"].default_value = metallic
        bsdf.inputs["Roughness"].default_value = roughness
        bsdf.inputs["Specular IOR Level"].default_value = 0.35
    return obj


def render(scene, obj, out, azimuth, elevation):
    corners = [obj.matrix_world @ Vector(c) for c in obj.bound_box]
    centre = sum(corners, Vector()) / 8
    size = max((max(c[i] for c in corners) - min(c[i] for c in corners)) for i in range(3))
    cam_data = bpy.data.cameras.new("cam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = size * 1.25
    cam = bpy.data.objects.new("cam", cam_data)
    scene.collection.objects.link(cam)
    a, e = math.radians(azimuth), math.radians(elevation)
    # Azimuth 0: looking at the side where the barrel points to the right of the picture (barrel is -Y in Blender).
    direction = Vector((-math.cos(a) * math.cos(e), -math.sin(a) * math.cos(e), math.sin(e)))
    cam.location = centre + direction * size * 4
    cam.rotation_euler = (centre - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    scene.render.filepath = str(out)
    bpy.ops.render.render(write_still=True)
    bpy.data.objects.remove(cam)


def main():
    obj_path, out = Path(sys.argv[1]), Path(sys.argv[2])
    scene = setup_scene()
    obj = load(obj_path)
    views = [("trois_quarts", 32, 12), ("cote", 0, 4), ("autre_cote", 180, 8), ("dessus_arriere", 215, 35)]
    files = []
    for name, az, el in views:
        target = out.with_name(f"{out.stem}_{name}.png")
        render(scene, obj, target, az, el)
        files.append(target)
    print("RENDERED " + " ".join(str(f) for f in files))


if __name__ == "__main__":
    main()
