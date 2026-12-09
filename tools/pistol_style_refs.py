"""PEAK-style reference images of the prank pistol, made with the local ComfyUI (D:\\IA\\ComfyUI_windows_portable).

Two series, to pick the reference that feels most like PEAK before TripoSG:
- "edit": Qwen-Image-Edit 2511 redraws the procedural render in PEAK's style, keeping its parts;
- "texte": Z-Image draws the same pistol from a text description only (more design freedom).
The workflow recipes are the ones of D:\\IA\\production (fiches.edit, nuit_prod.zimage); this script has its own
small client so nothing is written to the Submersion production log.
Usage: python pistol_style_refs.py <work_dir> <procedural_render.png>
"""
import json
import shutil
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

URL = "http://127.0.0.1:8188"
COMFY = Path(r"D:\IA\ComfyUI_windows_portable")
COMFY_IN = COMFY / "ComfyUI" / "input"
COMFY_OUT = COMFY / "ComfyUI" / "output"

STYLE = ("in the art style of the cozy co-op climbing video game PEAK by Aggro Crab: chunky cartoon proportions, soft rounded "
         "bevels on every edge, smooth stylized shading, matte hand-painted colours, vintage scout camping gear look, "
         "a polished 3D game item render")
PARTS = ("an orange painted metal body, a short fat barrel with a brass ring and a wine cork stuck in the muzzle, a green glass "
         "glue tank lying on top with brass end caps, a wooden grip wrapped with two bands of rope, a brass trigger guard")
FRAME = "Single object, three-quarter side view, centered, pure white background, no shadow, no hands, no text."

EDIT = f"Redesign this toy pistol as a game item {STYLE}. Keep the same parts: {PARTS}. {FRAME}"
TEXT = f"A toy prank pistol {STYLE}. It has {PARTS}. {FRAME}"


def alive():
    try:
        urllib.request.urlopen(URL + "/system_stats", timeout=3)
        return True
    except Exception:
        return False


def ensure_comfy(work):
    if alive():
        return
    print("starting ComfyUI…", flush=True)
    flags = 0x00000008 | 0x00000200  # DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP
    subprocess.Popen([str(COMFY / "python_embeded" / "python.exe"), "-s", "ComfyUI/main.py", "--listen", "127.0.0.1", "--port", "8188",
                      "--disable-auto-launch"], cwd=str(COMFY), creationflags=flags,
                     stdout=open(work / "comfyui.log", "a"), stderr=subprocess.STDOUT)
    for _ in range(120):
        time.sleep(3)
        if alive():
            print("ComfyUI ready", flush=True)
            return
    raise RuntimeError("ComfyUI does not start")


def run(prompt, label):
    t0 = time.time()
    req = urllib.request.Request(URL + "/prompt", data=json.dumps({"prompt": prompt}).encode(), headers={"Content-Type": "application/json"})
    pid = json.load(urllib.request.urlopen(req))["prompt_id"]
    while time.time() - t0 < 1800:
        time.sleep(3)
        h = json.load(urllib.request.urlopen(f"{URL}/history/{pid}", timeout=30))
        if pid in h:
            ok = h[pid].get("status", {}).get("status_str") == "success"
            print(f"{label}: {'OK' if ok else 'FAILED'} in {time.time() - t0:.0f} s", flush=True)
            if not ok:
                print(json.dumps(h[pid].get("status", {}).get("messages", [])[-1:])[:600])
                return None
            outs = [f for n in h[pid]["outputs"].values() for f in n.get("images", [])]
            return [COMFY_OUT / o.get("subfolder", "") / o["filename"] for o in outs]
    print(f"{label}: timed out")
    return None


# Same recipes as D:\IA\production\fiches.edit and nuit_prod.zimage.
def edit(ref_name, text, prefix, seed, w=1024, h=1024):
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": "qwen_image_edit_2511_lightning_4steps.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": "qwen_2.5_vl_7b_fp8_scaled.safetensors", "type": "qwen_image"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "qwen_image_vae.safetensors"}},
        "4": {"class_type": "ModelSamplingAuraFlow", "inputs": {"model": ["1", 0], "shift": 3.1}},
        "5": {"class_type": "LoadImage", "inputs": {"image": ref_name}},
        "6": {"class_type": "ImageScale", "inputs": {"image": ["5", 0], "upscale_method": "lanczos", "width": w, "height": h, "crop": "center"}},
        "7": {"class_type": "TextEncodeQwenImageEditPlus", "inputs": {"clip": ["2", 0], "prompt": text, "vae": ["3", 0], "image1": ["6", 0]}},
        "8": {"class_type": "TextEncodeQwenImageEditPlus", "inputs": {"clip": ["2", 0], "prompt": "", "vae": ["3", 0], "image1": ["6", 0]}},
        "9": {"class_type": "FluxKontextMultiReferenceLatentMethod", "inputs": {"conditioning": ["7", 0], "reference_latents_method": "index_timestep_zero"}},
        "10": {"class_type": "FluxKontextMultiReferenceLatentMethod", "inputs": {"conditioning": ["8", 0], "reference_latents_method": "index_timestep_zero"}},
        "11": {"class_type": "EmptySD3LatentImage", "inputs": {"width": w, "height": h, "batch_size": 1}},
        "12": {"class_type": "KSampler", "inputs": {"model": ["4", 0], "seed": seed, "steps": 4, "cfg": 1.0, "sampler_name": "euler",
                                                    "scheduler": "simple", "positive": ["9", 0], "negative": ["10", 0], "latent_image": ["11", 0], "denoise": 1.0}},
        "13": {"class_type": "VAEDecode", "inputs": {"samples": ["12", 0], "vae": ["3", 0]}},
        "14": {"class_type": "SaveImage", "inputs": {"images": ["13", 0], "filename_prefix": prefix}},
    }


def zimage(text, prefix, seed, w=1024, h=1024):
    return {
        "1": {"class_type": "UNETLoader", "inputs": {"unet_name": "z_image_turbo_int8_convrot.safetensors", "weight_dtype": "default"}},
        "2": {"class_type": "CLIPLoader", "inputs": {"clip_name": "qwen_3_4b_fp8_mixed.safetensors", "type": "lumina2"}},
        "3": {"class_type": "VAELoader", "inputs": {"vae_name": "ae.safetensors"}},
        "4": {"class_type": "ModelSamplingAuraFlow", "inputs": {"model": ["1", 0], "shift": 3.0}},
        "5": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": text}},
        "6": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["2", 0], "text": ""}},
        "7": {"class_type": "EmptySD3LatentImage", "inputs": {"width": w, "height": h, "batch_size": 1}},
        "8": {"class_type": "KSampler", "inputs": {"model": ["4", 0], "seed": seed, "steps": 9, "cfg": 1.0, "sampler_name": "euler",
                                                   "scheduler": "simple", "positive": ["5", 0], "negative": ["6", 0], "latent_image": ["7", 0], "denoise": 1.0}},
        "9": {"class_type": "VAEDecode", "inputs": {"samples": ["8", 0], "vae": ["3", 0]}},
        "10": {"class_type": "SaveImage", "inputs": {"images": ["9", 0], "filename_prefix": prefix}},
    }


def free():
    req = urllib.request.Request(URL + "/free", data=json.dumps({"unload_models": True, "free_memory": True}).encode(),
                                 headers={"Content-Type": "application/json"})
    urllib.request.urlopen(req, timeout=60)


if __name__ == "__main__":
    work, render = Path(sys.argv[1]), Path(sys.argv[2])
    out = work / "styles"
    out.mkdir(parents=True, exist_ok=True)
    ensure_comfy(work)
    shutil.copy(render, COMFY_IN / "peakversus_pistolet.png")
    for n in range(1, 5):
        target = out / f"edit_v{n}.png"
        if not target.exists():
            files = run(edit("peakversus_pistolet.png", EDIT, f"peak_versus/edit_v{n}", seed=100 + n), f"edit v{n}")
            if files:
                shutil.copy(files[0], target)
    for n in range(1, 5):
        target = out / f"texte_v{n}.png"
        if not target.exists():
            files = run(zimage(TEXT, f"peak_versus/texte_v{n}", seed=200 + n), f"texte v{n}")
            if files:
                shutil.copy(files[0], target)
    free()
    print(f"done -> {out}")
