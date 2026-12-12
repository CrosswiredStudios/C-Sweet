export function measure(element) {
    return [element?.naturalWidth || element?.videoWidth || 0,
            element?.naturalHeight || element?.videoHeight || 0];
}

const strokes = new WeakMap();

export function beginMask(canvas, width, height, diameter) {
    if (width < 1 || height < 1 || width * height > 16777216) throw new Error("Invalid mask dimensions");
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext("2d");
    const state = { diameter, dirty: false };
    strokes.set(canvas, state);
    ctx.lineCap = "round";
    ctx.lineJoin = "round";
    ctx.strokeStyle = "#fff";
    let pointer;
    function paint(evt, first) {
        const rect = canvas.getBoundingClientRect();
        const x = (evt.clientX - rect.left) * width / rect.width;
        const y = (evt.clientY - rect.top) * height / rect.height;
        ctx.lineWidth = state.diameter * width / rect.width;
        ctx.beginPath();
        ctx.moveTo(first ? x + .01 : state.x, first ? y : state.y);
        ctx.lineTo(x, y);
        ctx.stroke();
        Object.assign(state, { x, y, dirty: true });
    }
    canvas.onpointerdown = evt => {
        if (pointer !== undefined) return;
        pointer = evt.pointerId;
        canvas.setPointerCapture(pointer);
        paint(evt, true);
    };
    canvas.onpointermove = evt => { if (pointer === evt.pointerId) paint(evt, false); };
    canvas.onlostpointercapture = () => { pointer = undefined; };
}

export function brush(canvas, diameter) {
    const state = strokes.get(canvas);
    if (state) state.diameter = diameter;
}

export async function exportMask(canvas) {
    if (!strokes.get(canvas)?.dirty) return null;
    const out = document.createElement("canvas");
    out.width = canvas.width;
    out.height = canvas.height;
    const ctx = out.getContext("2d");
    ctx.fillStyle = "#000";
    ctx.fillRect(0, 0, out.width, out.height);
    ctx.drawImage(canvas, 0, 0);
    const file = await new Promise(resolve => out.toBlob(resolve, "image/png"));
    if (!file || file.size > 8388608) throw new Error("Mask too large");
    return new Uint8Array(await file.arrayBuffer());
}

export function stepFrame(video, step, fps) {
    video.pause();
    video.currentTime = Math.max(0, Math.min(video.duration,video.currentTime + step / fps));
    return video.currentTime;
}
