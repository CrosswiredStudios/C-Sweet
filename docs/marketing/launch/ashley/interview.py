"""Saturday at Two. Assemble the generated interview takes at their original speaking speed."""

from pathlib import Path
import subprocess
import json
import sys
import cv2 as cv
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import signal
from scipy.io import wavfile

root = Path(__file__).resolve().parent
w = Path(".artifacts/ashley-live")
out = Path("output/film")
out.mkdir(parents=True, exist_ok=True)
W, H, fps, rate = 1920, 1080, 24, 32000
cv.setNumThreads(5)
# Each in/out range is in source frames. Captions follow the generated speech in local seconds.
edits = [
    (
        "pilot",
        0,
        135,
        [
            (1.0, 2.30, "Host — What do you do for a living?"),
            (2.94, 5.37, "Ashley — I answer phones at a dentist’s office."),
        ],
    ),
    (
        "bills",
        6,
        175,
        [
            (0.62, 2.38, "Host — And you like working at your job?"),
            (3.19, 4.31, "Ashley — Uh…"),
            (4.54, 6.37, "Ashley — It’s a job. It helps pay the bills."),
            (6.4, 7.28, "[Both laugh]"),
        ],
    ),
    (
        "dream",
        0,
        241,
        [
            (0.79, 2.34, "Host — So what do you like doing? Like,"),
            (2.43, 4.23, "if you could be doing whatever you want."),
            (5.01, 6.17, "Ashley — Anything?"),
            (6.82, 9.99, "Ashley — Honestly… probably interior design."),
        ],
    ),
    (
        "phone",
        0,
        175,
        [
            (0.71, 1.93, "Host — Interior design?"),
            (2.73, 4.56, "[Ashley laughs]"),
            (4.81, 6.98, "Ashley — Okay, look. Let me show you something."),
        ],
    ),
    (
        "sis2",
        0,
        209,
        [
            (0.29, 2.77, "Ashley — Okay, this was my sister’s living room."),
            (3.66, 6.2, "She was ready to get rid of that couch."),
            (7.0, 8.68, "And this is what I did with it."),
        ],
    ),
    (
        "couch",
        0,
        175,
        [
            (0.04, 1.23, "Host — Oh, wow."),
            (1.82, 3.04, "Wait, that’s the same couch?"),
            (3.05, 4.46, "Ashley — Same couch."),
            (4.9, 7.29, "We just moved it over to that wall."),
        ],
    ),
    (
        "free2",
        0,
        74,
        [
            (0.38, 1.57, "Host — That’s beautiful, Ashley."),
            (1.78, 2.47, "Ashley — Thank you."),
        ],
    ),
    (
        "free2",
        101,
        243,
        [
            (4.82, 6.05, "Host — How much did you charge her?"),
            (7.39, 9.57, "Ashley — Oh, I did it for free."),
        ],
    ),
]


third = "--v3" in sys.argv
edition = "-v3" if third else ""
if third:
    plan = json.loads((root / "edit-v3.json").read_text("utf8"))
    edits = [(take["name"], take["start"], take["end"], take["lines"]) for take in plan]
holds = {take["name"]: take.get("extraFrames", 0) for take in plan} if third else {}
lengths = [b - a + holds.get(name, 0) for name, a, b, _ in edits]
total = sum(lengths)
room_frame = sum(lengths[:4])
duration = total / fps
room_start = room_frame / fps
movie = "C-Sweet-Ashley-interview" + edition + ".mp4"
subtitles = "Ashley-interview" + edition + ".en.vtt"


def seconds(frame):
    return frame / fps


def sample(frame):
    return round(frame * rate / fps)


def stamp(t):
    ms = round(t * 1000)
    return f"00:{ms // 60000:02d}:{ms % 60000 / 1000:06.3f}"


def readmix():
    offset = 0
    captions = []
    mix = np.zeros((sample(total), 2))
    for name, a, b, lines in edits:
        sr, x = wavfile.read(w / (name + ".wav"))
        assert sr == rate
        x = x.astype(float) / 32768
        x = signal.sosfilt(
            signal.butter(2, 72, fs=sr, btype="highpass", output="sos"), x, axis=0
        )
        blocks = x[: len(x) // 1600 * 1600].reshape(-1, 1600, 2)
        level = np.percentile(np.sqrt(np.mean(blocks**2, axis=(1, 2))), 85)
        gain = 0.092 / max(0.01, level)
        # Carry the end of Ashley's breath through the first camera cut.
        x = x[sample(a) : sample(b + 6 if name == "pilot" else b)] * gain
        if third and name == "free2":
            # Remove the offscreen host's false start. Keep the entire picture
            # and the answering breath, so her expression changes without a cut.
            question = x[round(4.44 * sr) : round(6.12 * sr)].copy()
            x[round(2.85 * sr) : round(6.12 * sr)] = 0
            x[round(4.06 * sr) : round(5.74 * sr)] = question
        x[:480] *= np.linspace(0, 1, 480)[:, None]
        tail = {"pilot": 7400, "bills": 2600, "bills3": 4200}.get(name, 640)
        x[-tail:] *= np.linspace(1, 0, tail)[:, None]
        start_sample = sample(offset)
        mix[start_sample : start_sample + len(x)] += x[: len(mix) - start_sample]
        for start, end, text in lines:
            captions.append(
                (
                    max(seconds(offset), seconds(offset - a) + start),
                    min(seconds(offset + b - a), seconds(offset - a) + end),
                    text,
                )
            )
        print(name, round(seconds(offset), 3), round(gain, 3))
        offset += b - a + holds.get(name, 0)
    assert offset == total
    # One continuous, low kitchen ambience across cuts.
    rng = np.random.default_rng(55)
    tone = signal.sosfilt(
        signal.butter(2, [100, 800], btype="bandpass", fs=sr, output="sos"),
        rng.normal(size=mix.shape),
        axis=0,
    )
    mix += 0.00115 * tone / np.std(tone)
    mix[:3200] *= np.linspace(0, 1, 3200)[:, None]
    mix[-12800:] *= np.linspace(1, 0, 12800)[:, None]
    wavfile.write(
        w / f"mix{edition}.wav", rate, (np.clip(mix, -0.98, 0.98) * 32767).astype("<i2")
    )
    assert all(c[1] <= d[0] + 0.001 for c, d in zip(captions, captions[1:]))
    (out / subtitles).write_text(
        "WEBVTT\n\n"
        + "\n\n".join(
            stamp(t) + " --> " + stamp(end) + "\n" + txt for t, end, txt in captions
        )
        + "\n",
        encoding="utf8",
    )


readmix()


def img(name):
    return cv.imread(str(root / (name + ".png")))


before = img("sister-v2")[:, :766].copy()
after = img("sister")[:, 770:].copy()


def ease(z):
    z = max(0, min(1, z))
    return z * z * (3 - 2 * z)


def cam(a, zoom=1, x=0.5, y=0.5, width=W, height=H):
    h, b = a.shape[:2]
    scale = max(width / b, height / h) * zoom
    return cv.warpAffine(
        a,
        np.float32(
            [[scale, 0, (width - b * scale) * x], [0, scale, (height - h * scale) * y]]
        ),
        (width, height),
        flags=cv.INTER_CUBIC,
        borderMode=cv.BORDER_REPLICATE,
    )


def font(fname, size):
    return ImageFont.truetype("C:/Windows/Fonts/" + fname + ".ttf", size)


def title():
    a = Image.new("RGBA", (800, 238))
    d = ImageDraw.Draw(a)
    d.rounded_rectangle((0, 0, 535, 212), radius=6, fill=(36, 24, 40, 223))
    d.rectangle((0, 0, 8, 220), fill="#ffbc90")
    d.text((41, 18), "Ashley", font=font("georgia", 85), fill="#fffaf1")
    d.text(
        (45, 135), "36    /    RECEPTIONIST", font=font("segoeuib", 33), fill="#ffd9b8"
    )
    return np.asarray(a)


def tag(msg):
    a = Image.new("RGBA", (225, 64))
    d = ImageDraw.Draw(a)
    d.rounded_rectangle((0, 0, 211, 62), radius=4, fill=(39, 27, 46, 223))
    d.text((105, 29), msg, font=font("segoeuib", 29), anchor="mm", fill="#fffbef")
    return np.asarray(a)


lower = title()
labels = [tag("BEFORE"), tag("AFTER")]


def overlay(frame, layer, x, y, alpha):
    part = frame[y : y + layer.shape[0], x : x + layer.shape[1]]
    mask = layer[:, :, 3:4].astype(np.float32) * (alpha / 255)
    part[:] = part * (1 - mask) + layer[:, :, 2::-1] * mask


if third:
    # Keep the camera fixed. Fade in the first photo by Ashley's side,
    # then hold the two rooms together through the host's reaction.
    first = cam(before, 1, 0.5, 0.5, 736, H)
    overlay(first, labels[0], 46, 46, 1)
    first[:, -4:] = 245
    compare = np.full((H, W, 3), 245, np.uint8)
    for x, photo, label in zip([0, 962], [before, after], labels):
        panel = cam(photo, 1, 0.5, 0.36, 958, H)
        overlay(panel, label, 46, 46, 1)
        compare[:, x : x + 958] = panel


def reveal(full, t):
    if 0.04 <= t < 10.33:
        alpha = ease((t - 0.04) / 0.42)
        both = ease((t - 2.87) / 0.36)
        end = ease((10.33 - t) / 0.5)
        if both < 1:
            cv.addWeighted(first, alpha, full[:, :736], 1 - alpha, 0, dst=full[:, :736])
        if both == 1:
            cv.addWeighted(compare, end, full, 1 - end, 0, dst=full)
        if 0 < both < 1:
            # Keep a single sharp image as the comparison opens.
            width = round(736 + 222 * both)
            left = cam(before, 1, 0.5, 0.50 - 0.14 * both, width, H)
            overlay(left, labels[0], 46, 46, 1)
            full[:, :width] = left
            full[:, width : width + 4] = 245
            right = cam(after, 1, 0.5, 0.36, W - width - 4, H)
            overlay(right, labels[1], 46, 46, 1)
            target = full[:, width + 4 :]
            cv.addWeighted(right, both, target, 1 - both, 0, dst=target)


def picture():
    i = 0
    for name, a, b, _ in edits:
        cap = cv.VideoCapture(str(w / (name + ".mp4")))
        if a:
            cap.set(cv.CAP_PROP_POS_FRAMES, a)
        for j in range(a, b):
            ok, frame = cap.read()
            if not ok:
                raise ValueError((name, j))
            t = i / fps
            full = (
                cam(frame, 1.48, 0.5, 0.062)
                if not third and name == "free2" and a
                else cam(frame)
            )
            if 1.77 <= t < 5.42:
                m = ease((t - 1.77) / 0.38) * ease((5.42 - t) / 0.37)
                overlay(full, lower, 100, round(739 + 18 * (1 - m)), m)
            if third:
                reveal(full, t - room_start)
            elif 30.68 <= t < 40.95:
                # Keep Ashley in motion beside the first photo until she reveals the second.
                x = round(960 * ease((t - 30.68) / 0.45))
                left = cam(before, 1.005 + 0.006 * (t - 30.68), 0.5, 0.38, 957, H)
                overlay(left, labels[0], 52, 46, 1)
                left = np.pad(left, ((0, 0), (0, 3), (0, 0)), constant_values=255)
                y = round(960 * ease((t - 36.78) / 0.45))
                if x:
                    full[:, :x] = left[:, 960 - x :]
                    if y < 960:
                        person = cam(frame, 1 + 0.047 * x / 960, 0.63, 0.18, W - x, H)
                        full[:, x:] = person
                if y:
                    right = cam(after, 1.006 + 0.008 * (t - 36.78), 0.5, 0.36, 957, H)
                    overlay(right, labels[1], 52, 46, 1)
                    right = np.pad(right, ((0, 0), (3, 0), (0, 0)), constant_values=255)
                    full[:, W - y :] = right[:, :y]
            if i == 78:
                cv.imwrite(
                    str(w / f"poster{edition}.jpg"),
                    cv.resize(full, (1152, 648), interpolation=cv.INTER_AREA),
                )
            fade = ease(t / 0.27) * ease((duration - t) / 0.62)
            if fade < 1:
                full = cv.convertScaleAbs(full, alpha=fade)
            yield full
            i += 1
            # Let her glance at the phone for another quarter second between lines.
            if b - j <= holds.get(name, 0):
                yield full
                i += 1
        cap.release()
    assert i == total


(w / f"chapters{edition}.txt").write_text(
    f";FFMETADATA1\ntitle=Saturday at Two | Interview concept\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND={round(room_start * 1000)}\ntitle=Kitchen table\n[CHAPTER]\nTIMEBASE=1/1000\nSTART={round(room_start * 1000)}\nEND={round(duration * 1000)}\ntitle=Her sister’s place\n",
    encoding="utf8",
)
cmd = [
    "ffmpeg",
    "-y",
    "-v",
    "error",
    "-f",
    "rawvideo",
    "-pix_fmt",
    "bgr24",
    "-s",
    "1920x1080",
    "-r",
    str(fps),
    "-i",
    "pipe:0",
    "-i",
    str(w / f"mix{edition}.wav"),
    "-i",
    str(out / subtitles),
    "-f",
    "ffmetadata",
    "-i",
    str(w / f"chapters{edition}.txt"),
    "-map",
    "0:v",
    "-map",
    "1:a",
    "-map",
    "2:s",
    "-map_metadata",
    "3",
    "-map_chapters",
    "3",
    "-vf",
    "scale=in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p",
    "-colorspace",
    "bt709",
    "-color_trc",
    "bt709",
    "-color_primaries",
    "bt709",
    "-c:v",
    "libx264",
    "-preset",
    "veryfast",
    "-crf",
    "16",
    "-c:a",
    "aac",
    "-ar",
    "48000",
    "-af",
    "loudnorm=I=-16:TP=-1.5:LRA=10",
    "-b:a",
    "192k",
    "-c:s",
    "mov_text",
    "-metadata:s:s:0",
    "language=eng",
    "-disposition:s:0",
    "0",
    "-movflags",
    "+faststart",
    str(out / movie),
]
with subprocess.Popen(cmd, stdin=subprocess.PIPE) as proc:
    for v in picture():
        proc.stdin.write(v.tobytes())
    proc.stdin.close()
    if proc.wait():
        raise SystemExit("Encoding failed")
