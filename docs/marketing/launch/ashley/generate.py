from pathlib import Path
import os, sys, logging, time, gc, json, subprocess, wave
from PIL import Image, ImageOps
import numpy as np

os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TRANSFORMERS_OFFLINE"] = "1"
art = Path(__file__).resolve().parent
here = Path(".artifacts/ashley-live").resolve()
here.mkdir(parents=True, exist_ok=True)
sys.path.insert(0, os.environ["COMFYUI_ROOT"])
names = sys.argv[1:]
sys.argv = [sys.argv[0]]
import faulthandler

faulthandler.enable()
import comfy_aimdo.control

comfy_aimdo.control.init(simple_vram_headroom=None, nvml_pressure=True)
import torch
import nodes, folder_paths, comfy.model_management as mm, comfy.samplers
import comfy_extras.nodes_minimax_h3 as h3
import comfy_extras.nodes_custom_sampler as cs
from comfy_extras.nodes_audio import VAEDecodeAudio

logging.basicConfig(level=logging.INFO, force=True)
from comfy.cli_args import args

if comfy_aimdo.control.init_devices(
    (d.index, int(args.vram_headroom * 1024**3)) for d in mm.get_all_torch_devices()
):
    comfy.model_patcher.CoreModelPatcher = comfy.model_patcher.ModelPatcherDynamic
    comfy.memory_management.aimdo_enabled = True
    print("Dynamic VRAM enabled")
for folder in ["diffusion_models", "text_encoders", "loras", "vae"]:
    folder_paths.add_model_folder_path(
        folder, str(Path(os.environ["COMFYUI_MODELS"]) / folder)
    )


def still(name, idx, W, H):
    if name == "pilot":
        # Match Ashley's exact pose across takes using frames of the rendered opener.
        raw = subprocess.check_output(
            [
                "ffmpeg",
                "-v",
                "error",
                "-i",
                str(here / "pilot.mp4"),
                "-vf",
                f"select=eq(n\\,{idx})",
                "-frames:v",
                "1",
                "-f",
                "rawvideo",
                "-pix_fmt",
                "rgb24",
                "pipe:1",
            ]
        )
        return (
            torch.from_numpy(
                np.frombuffer(raw, np.uint8).reshape(1, H, W, 3).copy()
            ).float()
            / 255
        )
    im = Image.open(art / (name + ".png")).convert("RGB")
    w, h = im.width // 2, im.height // (3 if name == "kitchen" else 2)
    y, x = divmod(idx, 2)
    im = im.crop((w * x + 3, h * y + 3, w * (x + 1) - 3, h * (y + 1) - 3))
    im = ImageOps.fit(im, (W, H), Image.Resampling.LANCZOS, centering=(0.5, 0.24))
    return torch.from_numpy(np.asarray(im).copy()).float()[None] / 255


def mem(tag):
    print(
        time.strftime("%H:%M:%S"),
        tag,
        "GB allocated",
        round(torch.cuda.memory_allocated() / 1e9, 1),
        flush=True,
    )


def unload():
    mm.unload_all_models()
    gc.collect()
    mm.soft_empty_cache()


def save(n, video, audio):
    raw = audio["waveform"][0].cpu().float().numpy().T
    print("Output", n, video.shape, raw.shape, audio["sample_rate"], flush=True)
    with wave.open(str(here / (n + ".wav")), "wb") as f:
        f.setparams((raw.shape[1], 2, audio["sample_rate"], 0, "NONE", "NONE"))
        f.writeframes((np.clip(raw, -1, 1) * 32760).astype("<i2").tobytes())
    with subprocess.Popen(
        [
            "ffmpeg",
            "-loglevel",
            "error",
            "-y",
            "-f",
            "rawvideo",
            "-pix_fmt",
            "rgb24",
            "-s",
            f"{video.shape[2]}x{video.shape[1]}",
            "-r",
            "24",
            "-i",
            "pipe:0",
            "-i",
            str(here / (n + ".wav")),
            "-pix_fmt",
            "yuv420p",
            "-c:v",
            "libx264",
            "-preset",
            "veryfast",
            "-crf",
            "14",
            "-c:a",
            "aac",
            "-b:a",
            "192k",
            str(here / (n + ".mp4")),
        ],
        stdin=subprocess.PIPE,
    ) as p:
        for z in video.split(8):
            p.stdin.write((z.clamp(0, 1) * 255).round().byte().cpu().numpy().tobytes())
        p.stdin.close()
        assert p.wait() == 0


def main():
    jobs = json.loads((art / "takes.json").read_text("utf8"))
    if names:
        jobs.update(json.loads((art / "takes-v3.json").read_text("utf8")))
    mem("start")
    v = nodes.VAELoader().load_vae("minimax_h3_video_vae_fp16.safetensors")[0]
    mem("video vae")
    queue = []
    clip = None
    for name in names or jobs:
        job = jobs[name]
        W, H = job.get("size", [896, 512])
        import hashlib

        fingerprint = hashlib.sha256(json.dumps(job, sort_keys=True).encode())
        for k in ("start", "end"):
            if k in job:
                ref = job[k][0]
                source = here / "pilot.mp4" if ref == "pilot" else art / (ref + ".png")
                fingerprint.update(source.read_bytes())
        path = here / (name + "-" + fingerprint.hexdigest()[:12] + ".pt")
        if not path.exists():
            if clip is None:
                clip = nodes.CLIPLoader().load_clip(
                    "qwen3vl_32b_minimax_h3_nvfp4_awq.safetensors", "minimax"
                )[0]
            mem("encode " + name)
            a = still(*job["start"], W, H)
            b = still(*job["end"], W, H) if "end" in job else None
            result = h3.MiniMaxH3ImageToVideo.execute(
                clip, v, job["prompt"], W, H, job["frames"], first_frame=a, last_frame=b
            )
            cond, latent = result[0], result[1]
            torch.save((cond, tuple(latent["samples"].unbind())), path)
            del cond, latent, result
        queue.append((name, job, path))
    del clip
    unload()
    mem("loading diffusion")
    m = nodes.UNETLoader().load_unet(
        "minimax_h3_fl2va_pruned_int8_convrot.safetensors", "default"
    )[0]
    m = nodes.LoraLoaderModelOnly().load_lora_model_only(
        m, "minimax_h3_fl2v_turbo_8step_v1.0_comfyui_bf16.safetensors", 1.0
    )[0]
    mem("loaded")
    for name, job, path in queue:
        cond, pair = torch.load(path, weights_only=True, map_location="cpu")
        latent = {"samples": comfy.nested_tensor.NestedTensor(pair)}
        sig = cs.BasicScheduler.execute(m, "simple", job.get("steps", 8), 1.0)[0]
        noise = cs.RandomNoise.execute(job.get("seed", 712473))[0]
        sampler = comfy.samplers.sampler_object("res_multistep")
        guider = cs.BasicGuider.execute(m, cond)[0]
        mem("sampling " + name)
        sample = cs.SamplerCustomAdvanced.execute(noise, guider, sampler, sig, latent)[
            0
        ]
        torch.save(tuple(sample["samples"].unbind()), here / (name + "-out.pt"))
        mem("sampled " + name)
        del guider, sample
    del m
    unload()
    av = nodes.VAELoader().load_vae("minimax_h3_audio_vae_fp32.safetensors")[0]
    for name, job, path in queue:
        pair = torch.load(
            here / (name + "-out.pt"), weights_only=True, map_location="cpu"
        )
        mem("decoding " + name)
        audio = VAEDecodeAudio.execute(av, {"samples": pair[1]})[0]
        video = nodes.VAEDecode().decode(v, {"samples": pair[0]})[0]
        save(name, video, audio)
        del video, audio
        mem("saved " + name)


with torch.inference_mode():
    main()
