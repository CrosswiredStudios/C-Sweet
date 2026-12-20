using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace CSweet.UI.Pages;

internal static class BuildPreview
{
    internal static async Task<string> LoadAsync(HttpClient http, string packageUrl, CancellationToken token)
    {
        using var response = await http.GetAsync(packageUrl + "?preview=1", token);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        token.ThrowIfCancellationRequested();
        return Create(bytes, response.Headers.ETag?.Tag?.Trim('"'));
    }

    // Only pass this document to an opaque-origin sandbox. Parse application markup entirely inside the iframe.
    internal static string Create(byte[] archive, string? digest)
    {
        if (archive.Length > 16777216 || Convert.ToHexStringLower(SHA256.HashData(archive)) != digest)
            throw new InvalidDataException("Invalid preview package.");
        using var zip = new ZipArchive(new MemoryStream(archive, false), ZipArchiveMode.Read);
        if (zip.Entries.Count > 4096 || zip.Entries.Sum(e => e.Length) > 67108864)
            throw new InvalidDataException("Preview exceeds the size limit.");
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            using var stream = entry.Open();
            var bytes = new byte[checked((int)entry.Length)];
            stream.ReadExactly(bytes);
            if (!files.TryAdd(entry.FullName, bytes)) throw new InvalidDataException("Duplicate asset.");
        }
        if (!files.ContainsKey("index.html")) throw new InvalidDataException("Missing entry point.");
        // Default JSON encoding escapes HTML delimiters in filenames. File content is always base64.
        return $$"""
            <!doctype html><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' 'wasm-unsafe-eval' data: blob:; style-src 'unsafe-inline' data: blob:; img-src data: blob:; media-src data: blob:; font-src data: blob:; connect-src data: blob:; base-uri 'none'; form-action 'none'; frame-src 'none'">
            <meta name="referrer" content="no-referrer">
            <script>
            (() => {
              const files = {{JsonSerializer.Serialize(files)}};
              const types = {js:'text/javascript',mjs:'text/javascript',css:'text/css',png:'image/png',
                jpg:'image/jpeg',jpeg:'image/jpeg',svg:'image/svg+xml',webp:'image/webp',gif:'image/gif',
                mp3:'audio/mpeg',ogg:'audio/ogg',wav:'audio/wav',wasm:'application/wasm',json:'application/json'};
              const local = raw => {
                const url = new URL(raw, 'https://site.invalid/');
                const path = decodeURIComponent(url.pathname.slice(1));
                if (url.origin !== 'https://site.invalid' || !Object.hasOwn(files, path)) return raw;
                return 'data:' + (types[path.split('.').pop()] || 'application/octet-stream') + ';base64,' + files[path];
              };
              const text = new TextDecoder().decode(Uint8Array.from(atob(files['index.html']), c => c.charCodeAt(0)));
              const page = new DOMParser().parseFromString(text, 'text/html');
              page.querySelectorAll('base,meta[http-equiv]').forEach(node => node.remove());
              for (const attr of ['src','href','poster'])
                page.querySelectorAll('['+attr+']').forEach(node => node.setAttribute(attr,local(node.getAttribute(attr))));
              const fetchAsset = window.fetch.bind(window);
              window.fetch = (url, ...args) => fetchAsset(typeof url === 'string' ? local(url) : url, ...args);
              document.write(page.head.innerHTML + page.body.outerHTML);
            })();
            </script>
            """;
    }
}
