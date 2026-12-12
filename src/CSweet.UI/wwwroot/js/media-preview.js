export function measure(element) {
    return [element?.naturalWidth || element?.videoWidth || 0,
            element?.naturalHeight || element?.videoHeight || 0];
}
