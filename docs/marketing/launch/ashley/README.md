# Saturday at Two

[Open the review copy](../../../../output/film/C-Sweet-Ashley.html) or [read the PDF](../../../../output/pdf/C-Sweet-Ashley.pdf). Use the arrows for each pair of frames. Edit lines to revise dialogue and camera directions. Type feedback under the relevant shot. Export review saves the script and notes as Markdown. Changes use browser storage when available, so export before moving the file. The local source is [index.html](index.html).

## Interview cut 3

[Watch the revised interview](../../../../output/film/C-Sweet-Ashley-interview-v3.mp4) or [review it with timecoded notes](../../../../output/film/Ashley-interview-v3-review.html). Keep the MP4 and HTML in the same folder. The player keeps feedback on this cut separate from earlier notes.

The camera stays in the same medium framing. Ashley hesitates at the thought of designing for a living, then shows what she did for her sister over the weekend. The host asks about the $400 cost of the room before asking how much she charged for her own time. Ashley and the interviewer are fictional, and the seven performances were generated with synchronized audio. This cut uses the same two room photos as cut 2.

The edit uses [these take settings](takes-v3.json) and [this timeline](edit-v3.json). To rebuild with the existing local takes, run just the final two commands from the repository root. To generate everything again, first configure ComfyUI as described below. The opening take supplies reference frames for the second command.

```powershell
& "$env:COMFYUI_ROOT/.venv/Scripts/python.exe" -B -u docs/marketing/launch/ashley/generate.py pilot free2
& "$env:COMFYUI_ROOT/.venv/Scripts/python.exe" -B -u docs/marketing/launch/ashley/generate.py bills3 dream3 shy3 weekend3 spend3
python docs/marketing/launch/ashley/interview.py --v3
node docs/marketing/launch/ashley/review.cjs --v3
```

## Moving interview preview

[Watch Ashley’s interview](../../../../output/film/C-Sweet-Ashley-interview.mp4) or [leave timecoded notes](../../../../output/film/Ashley-interview-review.html). Keep the HTML beside the MP4. The English captions are embedded in the MP4 and also available as [WebVTT](../../../../output/film/Ashley-interview.en.vtt).

This 55-second concept uses seven AI-generated performances. The interview is scripted and both speakers are fictional. MiniMax H3 generated motion and speech together from the storyboard references at 896 × 512. The edit is 1080p at 24 fps. Small differences in gaze, voice, lip timing and wardrobe can occur between takes. The two room photos at 00:30 are the approved storyboard crops. For a documentary release, film the actual participant and use her own story, photos and reactions.

Run from the repository root. The optional first command regenerates the takes on a compatible GPU using ComfyUI’s Python environment. Set COMFYUI_ROOT to the ComfyUI source folder and COMFYUI_MODELS to the shared models folder containing the H3 weights named in [generate.py](generate.py). The prompts, seeds and reference panels are in [takes.json](takes.json). With the MP4 and WAV takes already in .artifacts/ashley-live, run only the last two commands. The editor uses OpenCV, SciPy, NumPy, Pillow, Windows fonts and FFmpeg.

```powershell
& "$env:COMFYUI_ROOT/.venv/Scripts/python.exe" -B -u docs/marketing/launch/ashley/generate.py
python docs/marketing/launch/ashley/interview.py
node docs/marketing/launch/ashley/review.cjs
```

## Opening film preview

[Watch the first two shots](../../../../output/film/C-Sweet-Ashley-opening.mp4) or [open the English captions](../../../../output/film/Ashley-opening.en.vtt). The 55-second concept cut uses synthetic American voices, an original score, camera moves across still photographs and a simulated phone swipe. The people are fictional and the faces have no lip animation. The laugh and breath are temporary sound cues. Replace the voices and images with the actual interview for a documentary release.

The phone uses the same two crops as the storyboard. Shot 2 begins at 00:30. The dialogue is timed to this cut, so retime the mix if the voices change. Rebuild from the repository root with the cached [Mira voice assets](../film/README.md) for both cuts, Node, ONNX Runtime, NumPy, SciPy, OpenCV, Pillow, Windows fonts and FFmpeg.

```powershell
C:\Python313\python.exe docs/marketing/launch/ashley/voices.py
python docs/marketing/launch/ashley/mix.py
python docs/marketing/launch/ashley/render.py
```

### [Reaction shots](reactions.png)

Built-in image generation with the original kitchen sheet as reference.

Make a photographic continuity sheet for an interview film. Use the attached sheet ONLY as a reference for the exact woman's facial identity, gold hoop earrings, shoulder length tight brown curls, white shirt, rust corduroy overshirt and cozy sunlit kitchen. A NEW, high quality LANDSCAPE 16:9 rectangular contact sheet with exactly FOUR different cinematic photographs in a perfect 2x2 quadrant grid. Edge to edge, no gutters, no words, no logos, exactly 50% split both ways. Each quadrant is itself a widescreen 16:9 documentary film still. Cinematic naturalism, candid emotion, real sunlight, soft shadows, subtle grain, no airbrushing. Keep eyes fully visible. No laptop or computer in any shot. Ashley is talking to an interviewer just OFF camera on the left. Same person and scene in all 4 shots. 
TOP LEFT. Medium eye-level portrait of Ashley seated at her oak dining table with scattered upholstery swatches and speckled mug. Listening with a mild curious half-smile, hands resting casually, a little weary after work. She sits on RIGHT third with softly blurred indoor plants and wall art on left, kitchen and window behind. 
TOP RIGHT. Same setting tight facial close-up Ashley looking aside and breathing out, one eyebrow raised, humorous skepticism with lips pursed as if searching for a diplomatic answer. 
BOTTOM LEFT. Same Ashley throws her head back just a bit, caught mid genuine delighted laugh, hand resting on chest, expressive, relaxed. Candid reaction shot with visible teeth, slight crow's feet. 
BOTTOM RIGHT. Ashley beaming looking down at her black smartphone held in her hands just above the table. Screen turned to her. She's about to show the interviewer a photo she is proud of. Swatches in foreground. 
Precise 2x2 equal-size pictures, clean aligned center seams, no framing lines. No writing.

### [Interview details](inserts.png)

Built-in image generation with the reaction sheet as reference.

Use the attached photographic contact sheet as a reference for the EXACT same woman, colors, warm kitchen, rust corduroy shirt, gold hoops, brown curls and black phone. New photographic insert shots for the same interview. Make a wide 16:9 contact sheet, precisely 2 columns x 2 rows of FOUR equal 16:9 photographs, quadrants completely flush touching, split at 50% x 50%, no gaps or borders, no captions. 
TOP LEFT: Extreme closeup detail shot of her fingertip lightly brushing the sage, burnt sienna, and oyster colored woven upholstery fabric samples, her corduroy cuff just visible. Old oak kitchen table, off-white ceramic speckled mug out of focus near the top left. Luminous sidelight, shallow depth of field. No face.
TOP RIGHT: Wider conversational two shot from behind the male interviewer with short brown hair in a dark blue denim shirt whose back and blurred shoulder are on far left foreground, looking toward the SAME seated woman smiling at the table on the right and leaning forward in conversation with her hands lightly gesturing. Cup and fabric samples on table. No computer. 
BOTTOM LEFT: VIEW FROM INTERVIEWER. The same woman seated in the same kitchen is holding out a black smartphone upright toward us in one hand, the screen is completely blank black, tall, vertical, centered and facing directly at camera, screen unobstructed. A hero close up of the phone, straight-on at eye level, filling 85% of frame height, with her smiling face behind out of focus, on right. Phone in focus. No text. 
BOTTOM RIGHT: reverse medium close portrait of the SAME woman looking up from her phone with a modest, slightly sheepish, closed-lip smile, shoulders slightly raised in a 'what can you do' expression, bright eyes, lots of warmth. No laptop, late afternoon. 
Cinematic documentary realism, authentic people, face and hands. Rectilinear precise 2x2 divisions.

## Production notes

Ashley, her business, the visitor and all outcomes are fictional. Recruit a first-time decorator who wants to take clients and ask her to bring her own portfolio with permission to show it. Give her the choices about her name, availability, marketing message, spending and publication. Keep the sample responses off set. Record actual decisions and reactions, including skepticism and any unresolved difficulty. No booking is a paying customer until a sale occurs.

The website, calendar, email, marketing, automatic pause rule and attribution views are storyboard concepts. Check the production build, publishing and account permissions before filming. Test availability, cancellation, confirmation and duplicate booking prevention in a private environment. Show elapsed time and use a labeled demo for anything simulated. Never run a live ad or share customer information for a screen insert without explicit authorization. If there is no real inquiry, finish on her own decision about sharing the site. Never imply that a paid ad guarantees a call.

## Image sources

All three original photographic contact sheets were generated with the built-in image generation tool. The frames use CSS background positioning. The generated people and rooms stand in for a real interview and cleared portfolio photography. The second and third sheets use the first as a continuity reference. The unused room design options are excluded from the final story. The site, ad and product screens are HTML design concepts. The logo uses the existing C-Sweet icon.

### Shot 02, her sister’s room

The built-in image generation tool made a pair of concept photos. The storyboard uses the left half of the [bare-window revision](sister-v2.png) and the right half of the [original pair](sister.png) to preserve the approved photo. In the film, show the first photo before Ashley swipes to the second one.

#### Initial prompt

Create one landscape 3:2 diptych of realistic interior photos for a documentary storyboard. It is a carefully registered BEFORE and AFTER comparison of the same modest American living room, photographed with the exact same camera position and lens. TWO equal PORTRAIT PHOTOS occupying the left half and the right half edge to edge, touching precisely down the vertical center, no gap. No text, captions, words, borders, graphics or people. The same recognizable long, low sage green sofa with three cushions and slim tapered wood feet, and the same round oak coffee table in both images. Include the exact same double-hung window at the back on the left, same hardwood floors, cream walls, simple architectural details and ceiling height on both sides. Make the dramatic improvement come from a very creative but attainable rearrangement and true styling by someone who knows what she's doing. Candid warm documentary photography, realistic fabric texture, detailed natural light, strong legibility even at small size.
LEFT half: snapshot before, poorly arranged living room, the sage couch shoved awkwardly against the back wall partially blocking the window, limp gray throw, moving box and clutter, bare floor, framed landscape leaning unmounted on the wall, a pair of uninspiring short dingy curtains hung too low. Flat, dreary light. Whole sofa visible.
RIGHT half: the same living room and SAME sage sofa, this time pulled out and rotated to run along the right wall in beautiful perspective facing inward. Inviting magazine-worthy warmth. Pillows and throw in terracotta, natural ivory linen, rich texture; beautiful long warm white curtains hung near the ceiling to frame that SAME now unblocked window, sunshine and soft shadows across a large warm vintage patterned rug, landscape now hung above sofa, green potted tree in left corner, lamp, white vase of flowers on same round coffee table. Whole sofa in frame. The viewer must instantly see how beautifully put together this room is with the exact same furniture. Keep both finished images coherent, level, and their vertical center seam clean.

#### Revision prompt

Make exactly one small correction to this two-photo diptych. In the LEFT HALF ONLY (the before photograph), remove both pieces of short gray curtain fabric and remove their curtain rod and brackets completely. The left window must be fully bare from top to bottom, including the lower pane behind the sage couch. Restore the natural clear glass window, white frame and outdoor tree view behind them. Keep the left window's exact size and location, composition, furniture, green couch, box, objects and lighting identical. Leave the entire RIGHT HALF untouched, especially KEEP the long white curtains and high curtain rod on the right. Preserve the central division, exact aspect ratio, same camera framing, colors and details. No text or labels.

### [Kitchen and interview](kitchen.png)

Generate a single SQUARE contact sheet, 2 columns by 3 rows, six equal full bleed landscape photographs, documentary film storyboard. EXACT 2x3 GRID touching at x=50%, y=33.33% and 66.66%, NO gutters, strokes, words, type, logos, captions or numbers. Each frame is a complete 3:2 still photograph. Candid American indie doc, warm late afternoon light, natural color grade with gentle contrast, analog film grain, tangible uncluttered detail. SAME protagonist throughout, Ashley is a 36-year-old American woman, warm medium brown skin, shoulder length naturally curly dark brown hair parted to one side, small gold hoop earrings, an unbuttoned rust corduroy overshirt over a white crewneck tee and blue jeans. Approachable and expressive, no glamour. Modest lived-in midwestern American house, kitchen table, plants, pale walls and oak, soft side light. No one looks at camera. Read left to right.
TOP LEFT: medium-wide shot, we catch Ashley leaning over an old wooden dining table, sorting fabric samples next to a coffee cup and an inexpensive phone, glancing wryly up at offscreen interviewer.
TOP RIGHT: tight over her shoulder photo of her holding a black smartphone displaying a beautiful, believable photograph of a simple living room decorated with cushions, bright window, sage and terracotta. Her thumb is relaxed at the edge. No text.
MIDDLE LEFT: tight candid portrait of Ashley mid-conversation with interviewer just beside camera. She is skeptical, brows furrowed, half-smile fading, concerned about taking someone's money.
MIDDLE RIGHT: medium side angle, only an interviewer's jean jacket forearm slides an open silver laptop to her across the table, back of the laptop towards viewer, she leans in curious but uncertain.
BOTTOM LEFT: medium close three quarter portrait, she's typing at the laptop with a tentative amused expression, her eyes on the screen, seen past the silver laptop back, window behind her.
BOTTOM RIGHT: straight-on wide interior listing photo of the actual design challenge, NO PEOPLE. A plain, slightly messy, small rectangular living room with pale oak floors and bare cream walls. A worn caramel leather three-seat sofa against the central back wall, simple rust throw on right arm. A tall sunny white framed window on left wall. Faded blue upholstered armchair on RIGHT. Plain low light oak round coffee table, a few scattered toys, bare floor NO rug, small tan dog asleep on floor. Room looks flat and unfinished. Frame whole couch. 
Make all SIX images feel like adjacent frames of ONE real documentary film. No text anywhere, crisp seams.

### [Portfolio and reaction reference](room.png)

Use the provided storyboard as the reference for EXACT identity of the woman, room, wardrobe, color grade and grid dimensions. Make the NEXT six shots in her story. Produce another square 2-column by 3-row photographic contact sheet with 6 equal edge-to-edge 3:2 pictures, NO gutters, NO captions, NO words or logos. EXACT seams at x=50%, y=33.33%, 66.66%. Warm late afternoon, cinematic documentary photography. Maintain actress Ashley's exact face, shoulder length curly brown hair with highlights, gold hoops and burnt orange corduroy over white tee. Order left to right. 
TOP LEFT: Duplicate the bottom right living room shot from the reference with exact same camera angle and furniture (old caramel leather couch, rust throw, blue chair on right, round light oak coffee table, window left and little tan dog) BUT with the first proposed design choice, an impractical pristine bright WHITE FLUFFY shag rug covering most of the floor, a framed pair of art prints over the sofa. No people. 
TOP RIGHT: Three quarter shot in the same real kitchen as reference middle right, Ashley leaning forward to point toward laptop screen, making a 'really?!' raised eyebrow face mid-laugh at someone off screen. Laptop back to us.
MIDDLE LEFT: Final revised beautiful, attainable interior design. Exact same room shot from the top left same angle, same caramel couch in center with rust throw and light oak coffee table BUT now a gorgeous vintage low pile patterned washable rug with muted terracotta/denim/ochre patterns, blue chair moved over to the LEFT window, 2 framed art prints over couch, a cozy brass floor lamp and large green leafy plant at right, throw pillows, toys tucked in baskets, little tan dog napping on the patterned rug. No people.
MIDDLE RIGHT: Over Ashley’s shoulder looking at a laptop on the wooden table showing an elegant interior designer's presentation featuring the SAME final designed room photograph taking up most of the screen, a strip of small fabric and color swatches at bottom, no text. Textiles and ceramic mug beside laptop.
BOTTOM LEFT: intimate close up of Ashley with a genuine wide-eyed delighted expression of surprise, head tilted, hand just covering her smiling mouth, looking down to the laptop. Same kitchen. 
BOTTOM RIGHT: A wider, confident, relaxed Ashley at the wooden kitchen table on a phone call holding her black smartphone to her ear, her other hand rests on an open paper notebook, looking toward bright window with hopeful smile, laptop still there. Documentary realism, no captions, all SIX images the same size and same actor.

### [Appointment and campaign cutaways](appointments.png)

Create a new contact sheet of FOUR followup documentary film photographs. Use the attached six-frame sheet as a continuity reference ONLY, match the EXACT SAME Ashley, a 36 year old American woman with medium brown skin, shoulder length curly hair with subtle highlights, gold hoop earrings and rust corduroy open shirt over white crewneck tee. Match her real kitchen, pottery mug, oak table, sunlight, and warm unforced candid cinema color grade. NEW FORMAT wide 3:2 landscape sheet, precisely two equal columns x two equal rows, each landscape 3:2 photo a separate full edge-to-edge quadrant, exact seams at 50%, no gutters. No captions, lettering, logos or words anywhere.
TOP LEFT PHOTO: In the same kitchen, Ashley is facing away in three-quarter profile carefully photographing a neat arrangement of sage, terracotta and oatmeal fabric swatches with a smartphone, window light, real lived-in table, very tactile, genuine candid concentration.
TOP RIGHT PHOTO: high angle insert of her hands over a lined, open paper weekly planner with subtle tiny indistinct handwritten marks, her pen circling TWO adjacent Saturday time slots, coffee mug, edge of open laptop and textile swatches on same sunlit table. 
BOTTOM LEFT PHOTO: cutaway to a different woman, a casually dressed 40-year-old white American mom blonde straight hair tied in a bun wearing a pale blue chambray shirt, sitting on a worn caramel leather sofa at her own modest suburban home, a tan dog next to her. She looks down curiously at her phone, back of phone visible, she is discovering a local interior decorating service. Medium wide shot. 
BOTTOM RIGHT PHOTO: One week later, back with original protagonist Ashley at her kitchen table at dusk. Match Ashley's face, dark curls, hoop earrings exactly. This time a moss green knit sweater. She looks over the top of her phone toward an interviewer offscreen with a subtle genuinely surprised proud smile. Open silver laptop and open notebook on the table, warm table lamp, darkening blue window in background. Strong cinematic close up. 
Precisely FOUR landscape stills in a 2 by 2 grid with no margin.
