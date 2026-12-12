export function saveReceipt(type, bytes) {
    const extension = { "image/png": "png", "image/jpeg": "jpg", "application/pdf": "pdf" }[type];
    if (!extension) throw new Error("Unsupported receipt");
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob([bytes], { type: "application/octet-stream" }));
    link.download = "receipt." + extension;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
}
