# Agent marketplace branding

Agents can customize their marketplace cards in `csweet-plugin.json` with optional
`catalog` metadata. Supported by C-Sweet with Agent SDK **3.36.0**.

```json
{
  "publisher": { "id": "com.example", "name": "Example Company" },
  "catalog": {
    "summary": "Turns ideas into a prioritized product plan.",
    "longDescription": "Defines the product direction, organizes discovery, and delivers requirements and a roadmap your team can act on.",
    "imageUrl": "https://assets.example.com/product-manager.webp",
    "companyLogoUrl": "https://assets.example.com/company-logo.svg",
    "accentColor": "#1C6252"
  }
}
```

This is a fragment to merge into an existing valid manifest; keep the required role,
license, runtime, protocol, and capability declarations.

| Field | Meaning | Default |
| --- | --- | --- |
| `imageUrl` | Agent portrait, illustration, or branded artwork | Bundled neutral agent avatar |
| `companyLogoUrl` | Publisher/company logo | `publisher.name` as text |
| `accentColor` | Six-digit `#RRGGBB` accent | C-Sweet green (`#1C6252`) |
| `longDescription` | Plain text for expanded card and profile; up to 2,000 characters | `summary` |

All fields are optional. Omitted, null, and blank values preserve defaults. Manifest images
require absolute HTTPS URLs of at most 2,048 characters without embedded credentials.
Failed image requests also use the corresponding fallback. Use square artwork with
the subject near the center; the front crops it to fill the image area. Company logos
are contained, keeping their aspect ratio. Existing `iconUrls` keep their icon meaning
and are not assumed to be portraits or publisher logos.

The collapsed card shows image, publisher branding, name, role, short summary, and
an explicit Explore agent control. Hover, keyboard focus, or tap opens the sliding
panel. Escape, Close, or a tap outside dismisses it. Moving between the panel and its
actions keeps it open. Reduced-motion preferences disable the transition.

Meet Agent opens a profile. Review and hire continues the existing hiring review;
unavailable/disabled agents stay visible with their state but cannot be hired.
Long descriptions scroll inside the detail area while the Meet Agent action stays
visible. Description text is HTML-escaped. Accent values cannot inject CSS; button
foreground colors are chosen for contrast.

Installed and local manifests, `CSweet:Marketplace:FirstPartyAgents` entries (same
field names), and remote discovery responses carry the optional fields. Existing
catalog entries work without changing their configuration. Remote publishers must
serve these fields in the discovery response to customize their pre-install cards.
No database migration or reconfiguration of existing installations is required;
new manifest metadata takes effect when that agent version is imported/refreshed.

## Verification

The SDK release must be packed and published before consumers restore 3.36.0 from
NuGet. For local verification, add the generated package directory as a restore
source and set `UseLocalCSweetAgentSdk=false` to verify the actual package contract.

## Temporary first-party portraits

The first-party JSON catalog is a temporary bridge while the live marketplace is
unfinished. The intended long-term sources are the live marketplace and downloaded,
locally installed agents for air-gapped systems. This artwork update does not change
catalog discovery or implement that future migration.

The bundled listings in `src/CSweet.Api/first-party-agents.json` use unique portraits
and coordinated accents. OpenHands Developer intentionally uses the default avatar.
JPEG and PNG portraits live in `src/CSweet.UI/wwwroot/images/agents/` and are served
from `_content/CSweet.UI/images/agents/<slug>-v1.jpg` or the corresponding PNG path.
The UI accepts these local paths alongside HTTPS URLs. Publisher manifests still
require HTTPS for images.

The collection was generated with the built-in image generation tool. Reproducible
art direction, individual prompts, roles, and accent colors are recorded in
[the portrait prompt set](../design/agent-portrait-prompts.json). Missing or failed
portraits still use the default avatar; missing logos still show the company name.

For new portraits, use Evelyn Brooks (`chief-of-staff-v1.jpg`) and Victor Lin
(`video-game-technical-director-v1.jpg`) as visual references. Match their natural
adult proportions, individual hair strands, subtle skin texture and soft studio
lighting. Frame the subject from mid-chest up, with the full hairstyle visible
and a muted background. Compare the result at card size alongside both references.

## Finance specialist portraits

`MarketplaceAgentPresentation.PortraitUrl` resolves a first-party HTTPS source in the
C-Sweet main branch's UI artwork directory to the matching bundled portrait for offline
display. The existing bundled-path validator limits this mapping to versioned JPEG and PNG
filenames. Unrelated publisher URLs pass through the normal HTTPS checks.

The nine [Finance specialists](features/finance-books.md#setup) use individual display names
in the catalog and retain their role titles in their manifests. Each GitHub repository
ships its own `assets/branding/portrait-v1.jpg`. The catalog uses the corresponding
bundled `finance-<slug>-v1.jpg` portrait for offline display. Use the original Evelyn and Victor references above with the
following individual briefs for the built-in image generator. Frame each portrait as a
square, eye-level studio portrait with softly rendered, natural adult features and a
small margin above the hair. Avoid props, lettering and frames.

* `bookkeeper` (#316359) — Black woman in her early 40s with swept-back natural braided hair neatly tied into a low bun, warmly amused eyes, small hammered gold earrings, a sage green woven blazer and ivory top on a misty warm gray studio backdrop.
* `accounts-payable` (#495979) — Mexican American man about 37, medium bronze complexion, dark brown short waves, neat mustache and short beard, defined cheekbones, tailored midnight blue herringbone blazer with pale blue shirt on a soft desaturated blue gray backdrop.
* `accounts-receivable` (#864E58) — Woman about 46 with a warm fair complexion, subtle freckles, copper red hair in a neat shoulder-length wavy bob with side part, gently smiling hazel eyes, muted wine blazer over dove gray shell, on a warm light stone background.
* `financial-analyst` (#3B697F) — Korean American woman age 34 with a neat jaw-length black bob tucked behind one ear, confident half-smile, navy blue pinstriped blazer, high neck sea blue blouse, tiny pearl studs on a pale neutral blue studio background.
* `property-manager` (#795939) — Confident stocky Black man in his early 50s, bald head, close cropped salt-and-pepper beard, expressive eyebrows and relaxed smile. Tobacco brown tweed jacket and open-collar powder blue shirt on a gentle slate-blue background.
* `payroll-specialist` (#744C72) — Indian American woman in her early 50s with center-parted soft dark brown hair, some wisps of gray, tied back neatly. Delicate thin gold rimmed oval glasses, natural smile, plum jacket, cream blouse on a muted light lavender gray backdrop.
* `personal-financial-planner` (#305E60) — Approachable white man around age 44 with sandy hair swept to one side with individual strands, kind gray-blue eyes with fine smile lines. Clean shaven, teal-blue softly textured wool blazer over a pale champagne crew neck on a muted ice gray background.
* `internal-auditor` (#515576) — Older Lebanese American woman in her late 50s, warm olive skin, striking thick silver hair in a sculpted chin-length bob tucked behind ear, arched dark brows, calm closed mouth smile. Structured deep indigo blazer with ivory collared blouse on a subtle pale blue background.
* `document-reviewer` (#426652) — Young adult Southeast Asian man in his early thirties with slightly tousled natural black hair brushed up, warm complexion, dark fine rectangular eyeglasses, clean shaven and friendly. Moss green soft corduroy jacket over a light gray crew neck on a gray sage background.

## Agent names and portable branding

Bundled display names are independent of role keys and agent IDs. The six Business
Affairs listings use fictional names here while their source manifests use role titles.
Their `LicenseRef-Unspecified` value records the absence of a declared license.
Local source listings read their own manifest metadata. See the
[Development catalog guide](../../Plugins/Agents/README.md) for setup.

Publishers can provide `assets/branding/portrait-v1.jpg` and
`assets/branding/csweet-icon.svg` via `catalog.imageUrl` and `catalog.companyLogoUrl`.
The embedded catalog uses bundled assets, including `_content/CSweet.UI/images/csweet-icon.svg`.

| Agent | Role |
| --- | --- |
| Priya Raman | Chief Financial Officer |
| Elena Morales | Tax Preparer |
| Simone Walker | Chief Business Affairs Officer |
| Theo Park | Formation Coordinator |
| Nora Flynn | Filing Coordinator |
| Vikram Rao | IP Records Specialist |
| Iris Tran | Public Research Specialist |
| Elias Brooks | Records Coordinator |
| Elena Marquez | Chief Marketing Officer |
| Maya Torres | Social Media Manager |
| OpenHands Developer | Software Developer |
| Marcus Vale | Video Game Director |
| Kai Nakoa | Generative Artist |
| RealtyLeadsAI Lead Research Analyst | Lead Research Analyst |
| RealtyLeadsAI Acquisitions Manager | Acquisitions Manager |
| Arjun Mehta | Infrastructure Engineer |
| Evelyn Brooks | Chief of Staff |
| Maya Patel | Product Manager |
| Naomi Chen | Creative Director |
| Gabriel Reyes | Video Game Producer |
| Daniel Kim | Software Developer |
| Claire Morgan | Software Architect |
| Priya Shah | Software QA |
| Marcus Bennett | Video Game Art Director |
| Clara Hayes | Video Game Artist |
| Samir Haddad | Video Game Audio Designer |
| Avery Coleman | Video Game Build Release Engineer |
| Adrian Silva | Video Game Engineer |
| Hana Mori | Video Game Designer |
| Owen Reed | Video Game Level Designer |
| Nadia Ellis | Video Game Narrative Designer |
| Elena Torres | Video Game Playtest Researcher |
| Rohan Desai | Video Game QA |
| Leila Morgan | Video Game Technical Artist |
| Victor Lin | Video Game Technical Director |
| Julia Bennett | Video Game UI UX Accessibility Designer |
| Jordan Mitchell | YouTube Manager |
