"""Check rendered Business Affairs pages with the app stylesheet cascade, offline."""
import argparse
import json
from pathlib import Path

from playwright.sync_api import sync_playwright

ROOT = Path(__file__).resolve().parents[1]
SECTIONS = ("overview", "company", "ein", "filings", "ip", "dates", "documents")
WIDTHS = (320, 390, 768, 920, 1024, 1360, 1600)


def styles(output):
    obj = output / "build/obj/CSweet.UI"
    packages = json.loads((obj / "project.assets.json").read_text(encoding="utf-8-sig"))
    mud = next(item["path"] for key, item in packages["libraries"].items() if key.lower().startswith("mudblazor/"))
    sheet = next(Path(folder) / mud / "staticwebassets/MudBlazor.min.css"
                 for folder in packages["packageFolders"] if (Path(folder) / mud).is_dir())
    # Keep the same load order as CSweet.App/wwwroot/index.html.
    files = [sheet, ROOT / "src/CSweet.UI/wwwroot/css/app.css",
             obj / "release/scopedcss/projectbundle/CSweet.UI.bundle.scp.css"]
    return "\n".join(file.read_text(encoding="utf-8-sig") for file in files)


# The global business workspace anchor rule previously painted primary links with
# the same color as their background. Check the cascade, including color-mix().
CHECK = """() => {
    const context = document.createElement("canvas").getContext("2d");
    function luminance(color) {
        context.clearRect(0, 0, 1, 1);
        context.fillStyle = color;
        context.fillRect(0, 0, 1, 1);
        const [r, g, b, a] = context.getImageData(0, 0, 1, 1).data;
        if (a !== 255) throw Error("Expected an opaque button color: " + color);
        const linear = c => c <= .04045 ? c / 12.92 : ((c + .055) / 1.055) ** 2.4;
        return .2126 * linear(r/255) + .7152 * linear(g/255) + .0722 * linear(b/255);
    }
    if (document.documentElement.scrollWidth > innerWidth) throw Error("Horizontal overflow");
    const visible = el => el.getClientRects().length > 0;
    const nav = document.querySelector(".sections");
    const active = nav.querySelector("[aria-current=page]");
    if (!visible(active) && !visible(nav.querySelector("select"))) throw Error("Section picker hidden");
    const actions = [...document.querySelectorAll(".desk .primary, .assistant .primary")]
        .filter(el => !el.closest("details:not([open])"));
    if (!actions.some(el => el.closest(".desk"))) throw Error("Missing primary action");
    if (visible(active)) actions.push(active);
    return Math.min(...actions.map(el => {
        const label = el.innerText.trim();
        if (!visible(el) || !label || el.scrollWidth > el.clientWidth + 1)
            throw Error("Missing or clipped action: " + label);
        const style = getComputedStyle(el);
        const fg = luminance(style.color), bg = luminance(style.backgroundColor);
        const ratio = (Math.max(fg, bg) + .05) / (Math.min(fg, bg) + .05);
        if (ratio < 4.5) throw Error(label + " contrast " + ratio);
        return ratio;
    }));
}"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="Rendered fixtures and build folder")
    parser.add_argument("--channel", help="Installed Chromium browser, e.g. chrome or msedge")
    parser.add_argument("--screenshots", action="store_true")
    args = parser.parse_args()
    ratios = []
    with sync_playwright() as driver:
        browser = driver.chromium.launch(channel=args.channel)
        page = browser.new_page(offline=True)
        page.set_content("""<!doctype html><html><head><meta charset="utf-8"><style>
            :root { --mud-appbar-height:64px; --mud-typography-default-font-family:Arial,sans-serif;
                    --mud-typography-default-font-size:16px; --mud-typography-default-font-weight:400;
                    --mud-typography-default-lineheight:1.5; }
            </style></head><body><div class="mud-layout">
            <main class="mud-main-content" style="padding:0;margin:0"><div class="content"></div></main>
            </div></body></html>""")
        page.add_style_tag(content=styles(args.output))
        for section in SECTIONS:
            html = (args.output / f"{section}.html").read_text(encoding="utf-8-sig")
            page.eval_on_selector(".content", "(el, html) => el.innerHTML = html", html)
            for theme in ("light", "gold"):
                page.eval_on_selector(".mud-layout", "(el, theme) => el.dataset.appearance = theme", theme)
                for width in WIDTHS:
                    page.set_viewport_size({"width": width, "height": 800})
                    case = f"{section}-{theme}-{width}"
                    try:
                        ratios.append(page.evaluate(CHECK))
                    except Exception as error:
                        raise RuntimeError(case) from error
                    if args.screenshots and width in (390, 1360):
                        page.screenshot(path=args.output / f"{case}.png", full_page=True, animations="disabled")
                    closed = page.locator("details.export:not([open])")
                    if closed.count():
                        closed.evaluate_all("els => els.forEach(el => el.open = true)")
                        ratios.append(page.evaluate(CHECK))
                        page.locator("details.export").evaluate_all("els => els.forEach(el => el.open = false)")
        browser.close()
    print(f"Passed {len(ratios)} layouts. Minimum filled control contrast {min(ratios):.2f}:1.")


if __name__ == "__main__":
    main()
