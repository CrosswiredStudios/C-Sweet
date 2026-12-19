# Mira’s first pottery class

[Watch cut 2](../../../../output/film/C-Sweet-Mira-v2.mp4) · [Review by scene](../../../../output/film/Mira-review-v2.html) · [English captions](../../../../output/film/Mira-v2.en.vtt) · [Dialogue and scene timing](story-v2.cjs)

Cut 2 runs 2:57. Mira opens at the wheel. Evelyn starts the website and marketing work in parallel. The team reports back at 1:37. Eight students checking in at 2:08 represent $520 in class sales at $65 per student. The same seats are counted once. The tax preparer arrives at 2:27, and Mira reviews a draft before the final return to the studio. The website release is on hold for review.

The conversations, bookings, financial records and agent activity are illustrative. Theo prepares a checklist for the owner. The tax preparer requests read-only access and leaves filing to Mira. No accounts were connected, no posts were published and no returns were filed.

### Rebuild cut 2

Use the same prerequisites and cached base model as the first cut below. These additional voices come from the same model revision. The two cuts have separate render folders, outputs and review notes.

```powershell
hf download onnx-community/Kokoro-82M-v1.0-ONNX voices/am_michael.bin voices/am_fenrir.bin voices/af_kore.bin voices/af_nova.bin voices/af_sky.bin voices/bf_isabella.bin --revision 1939ad2a8e416c0acfeecc08a694d14ef25f2231 --local-dir .artifacts/mira-cut-v2/voice-model --max-workers 3
node docs/marketing/launch/film/story-v2.cjs
python docs/marketing/launch/film/speak.py --v2
node docs/marketing/launch/film/story-v2.cjs --time
node docs/marketing/launch/film/render.cjs --v2
python -B docs/marketing/launch/film/score.py --v2
node docs/marketing/launch/film/finish.cjs --v2
```

The timing pass reads the recorded durations and adds pauses between speakers. After dialogue changes, review [picture cues](scenes-v2.js), [music and captions](longcut.py) and the scene timing printed by the script. The score follows this 177-second edit. Run the renderer with `--v2 --study` to generate proof sheets.

## First cut · Can you send me the link?

[Watch the film](../../../../output/film/C-Sweet-Mira-v1.mp4) · [Review by scene](../../../../output/film/Mira-review-v1.html) · [English captions](../../../../output/film/Mira-v1.en.vtt)

First review cut of film A, 92 seconds, 1920 × 1080 at 30 fps. The MP4 has 19 chapters including the opener, a selectable English subtitle track and 48 kHz stereo audio. Keep the HTML and MP4 together. Open the HTML in a browser, select a scene and start a note to pause at that time. Download notes as text to share them. No service receives the notes.

## Editorial decisions

Mira and her student are fictional. The cut gives the student the name Jules to connect the first message with the roster. The illustrations use camera moves and animated overlays. The four speaking parts use synthetic voices. [Artwork and prompts](../art/README.md) document the original plates. The [brand animation](../brand/motion.js) uses the C as the first letter of the name.

This is a narrative concept using the approved [Film A script](../boards.js). The brief, filing checklist, booking flow and checkout are staged. The class capacity test is separate from the later booking. Before public distribution, verify the featured workflow, permissions, website, links and payment provider test on a configured build. Mira makes her own filing decisions. No state filing, deployment or payment was attempted.

## Edit the cut

- Change timing or dialogue in `films[0]` in [boards.js](../boards.js). Regenerate the shot map with [dialogue.cjs](dialogue.cjs). It reads the storyboard source, independently of private notes stored in the browser.
- [speak.py](speak.py) caches each line in `.artifacts/mira-cut/speech`. Rebuild changed lines and check pronunciation by ear. The voice assignments are Mira (af_heart), customer and student (af_bella), Evelyn (bf_emma) and the closing narrator (af_sarah).
- [scenes.js](scenes.js) contains the picture edits by shot ID. [render.cjs](render.cjs) writes the silent picture and the two brand sounds. Add `--study` for proof sheets instead of encoding the full movie.
- [score.py](score.py) writes the music, effects and dialogue stems and stereo mix to `.artifacts/mira-cut`. Check the separate A13 pause and the cue times if the script changes. Re-time the score and chapter checks if the total duration changes.
- [finish.cjs](finish.cjs) assembles the MP4, chapters, poster and [review template](review.html). For notes about the mix alone, run only the last two steps. Increment the filenames and review storage key for a new cut to retain earlier versions.

## Local rebuild

From the repository root, use Node, Chromium with the Playwright installation in `tools/csweet-promo`, FFmpeg and ffprobe, Segoe UI, Georgia, Python with NumPy 2.2.3 and ONNX Runtime 1.21.0, and the Hugging Face CLI. The first two commands fetch dependencies once. The remaining steps run locally with the cached files.

```powershell
npm.cmd install --prefix .artifacts/mira-cut --ignore-scripts --no-fund --no-audit phonemizer@1.2.1
hf download onnx-community/Kokoro-82M-v1.0-ONNX onnx/model.onnx voices/af_heart.bin voices/af_bella.bin voices/af_sarah.bin voices/bf_emma.bin config.json tokenizer.json --revision 1939ad2a8e416c0acfeecc08a694d14ef25f2231 --local-dir .artifacts/mira-cut/voice-model --max-workers 3
node docs/marketing/launch/film/dialogue.cjs
python docs/marketing/launch/film/speak.py
node docs/marketing/launch/film/render.cjs
python docs/marketing/launch/film/score.py
node docs/marketing/launch/film/finish.cjs
ffmpeg -v error -xerror -i output/film/C-Sweet-Mira-v1.mp4 -map 0:v -map 0:a -f null -
```
