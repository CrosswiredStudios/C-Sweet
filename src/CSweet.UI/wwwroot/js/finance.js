export function saveOfficialTransfer(bytes, entity = "") {
    const suffix = /^[a-z][a-z-]{0,19}$/.test(entity) ? "-" + entity : "";
    saveLocalArchive(bytes, "2025-California-official-forms-kit" + suffix + ".zip");
}

export function saveFormDrafts(bytes, year = 2026) {
    saveLocalArchive(bytes, year === 2025 ? "2025-review-DO-NOT-FILE.zip" : "2026-review-DO-NOT-FILE.zip");
}

function saveLocalArchive(bytes, filename) {
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([bytes], { type: "application/zip" }));
    link.download = filename;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 30000);
}

export function saveWageDraft(bytes) {
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([bytes], { type: "application/pdf" }));
    link.download = "2026-wage-review-DO-NOT-FILE.pdf";
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 30000);
}

export function saveReceipt(type, bytes) {
    const extension = { "image/png": "png", "image/jpeg": "jpg", "application/pdf": "pdf" }[type];
    if (!extension) throw new Error("Unsupported receipt");
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([bytes], { type: "application/octet-stream" }));
    link.download = "receipt." + extension;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}
