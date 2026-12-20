export async function fullscreen(frame) {
    await frame.requestFullscreen();
    frame.focus();
}
