"""Generates several full-resolution TripoSG meshes of one reference image (one per seed), without simplification.

The pipeline is loaded once; every seed is saved as a .ply next to a small log. A finer marching grid than the
default (flash octree depth 10 instead of 9) keeps the thin parts: rings, rope turns, trigger guard.

Run from the TripoSG folder with its environment:
  cd D:\\IA\\3d-triposg
  .venv\\Scripts\\python.exe <this file> <reference.png> <out_dir> [steps] [depth] [seeds...]
"""
import os
import sys
import time
from pathlib import Path

import numpy as np
import torch
import trimesh

ROOT = Path.cwd()
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "scripts"))

from triposg.pipelines.pipeline_triposg import TripoSGPipeline  # noqa: E402
from image_process import prepare_image  # noqa: E402
from briarmbg import BriaRMBG  # noqa: E402


def main():
    ref, out_dir = Path(sys.argv[1]), Path(sys.argv[2])
    steps = int(sys.argv[3]) if len(sys.argv) > 3 else 100
    depth = int(sys.argv[4]) if len(sys.argv) > 4 else 10
    seeds = [int(s) for s in sys.argv[5:]] or [42, 7, 123, 2024, 31337, 99]
    out_dir.mkdir(parents=True, exist_ok=True)

    device, dtype = "cuda", torch.float16
    rmbg = BriaRMBG.from_pretrained("pretrained_weights/RMBG-1.4").to(device)
    rmbg.eval()
    pipe = TripoSGPipeline.from_pretrained("pretrained_weights/TripoSG").to(device, dtype)
    image = prepare_image(str(ref), bg_color=np.array([1.0, 1.0, 1.0]), rmbg_net=rmbg)
    image.save(out_dir / "entree.png")

    for seed in seeds:
        target = out_dir / f"seed_{seed}.ply"
        if target.exists():
            print(f"seed {seed}: already done", flush=True)
            continue
        start = time.time()
        used_depth = depth
        while True:
            try:
                with torch.no_grad():
                    out = pipe(
                        image=image,
                        generator=torch.Generator(device=device).manual_seed(seed),
                        num_inference_steps=steps,
                        guidance_scale=7.0,
                        flash_octree_depth=used_depth,
                    ).samples[0]
                break
            except torch.cuda.OutOfMemoryError:
                torch.cuda.empty_cache()
                if used_depth <= 9:
                    raise
                used_depth -= 1
                print(f"seed {seed}: out of memory, retrying at depth {used_depth}", flush=True)
        mesh = trimesh.Trimesh(out[0].astype(np.float32), np.ascontiguousarray(out[1]))
        mesh.export(target)
        torch.cuda.empty_cache()
        print(f"seed {seed}: {len(mesh.faces)} faces, depth {used_depth}, {time.time() - start:.0f} s", flush=True)
    print("DONE", flush=True)


if __name__ == "__main__":
    os.environ.setdefault("PYTORCH_CUDA_ALLOC_CONF", "expandable_segments:True")
    main()
