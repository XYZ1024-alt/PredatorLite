---
name: predatorlite-docs-design
description: Presentation design system for the PredatorLite technical documentation site, covering editorial landing pages, technical reference documentation pages, dark and light themes, custom landing components, and Starlight style overrides for technical readers on desktop and mobile viewports.
version: 4262640
---

# Documentation Design System

## 1. Scope and Priority

- `[MUST]` This system governs the web documentation site's two page types—Editorial Landing Page and Technical Documentation Page—plus its shared header, navigation rails, typography, tables, code blocks, callouts, custom landing components, and dark/light themes.
- `[MUST]` This system does not apply to native desktop application windows, installer dialogs, system-tray menus, or printed manuals.
- `[MUST]` Resolve conflicts in strict priority order: (1) factual accuracy and explicit user requirements, (2) accessibility and contrast compliance, (3) reader task clarity, (4) host documentation framework semantics, (5) brand visual expression, (6) ambient decorative details.

## 2. Brand and Readers

- `[MUST]` Every brand trait translates to an observable visual or interactive behavior rather than an abstract adjective:
  - **Instrument Precision** -> Align structural containers to a shared grid with `1px` hairline dividers (`var(--pl-border)`), `4px`–`6px` corner radii, monospaced `tabular-nums` metadata indices, and zero resting drop-shadow elevation on cards or matrices.
  - **Restrained Signal Accent** -> Reserve the single electric-cyan / cobalt accent (`var(--pl-accent)` / `var(--pl-accent-text)`) strictly for primary actions, active navigation rails, inline links, section indices, live marker dots, and focus rings; keep surrounding chrome neutral obsidian-carbon or ceramic mineral-white.
  - **Direct Visual Proof** -> Display full-resolution application imagery on an unobstructed `1080px`-max architectural stage instead of cramped thumbnail slots, and never block first-viewport scanning with interrupting notice banners.
- `[SHOULD]` (Decision — target audience reads dense technical references and setup guides on desktop and mobile) Favor scannable left-aligned layouts, crisp typographic hierarchy, and compact vertical rhythm so readers locate commands, tables, and cross-links without scrolling past decorative padding.
- `[MUST]` Keep copy concise and matter-of-fact: state direct facts, exact measurements, and concrete conditions; omit promotional filler, exclamation marks, and self-referential UI commentary.

## 3. Page Structure and Composition

### 3.1 Editorial Landing Page

- `[MUST]` Use the host framework's wide non-sidebar splash layout (`--sl-content-width: 67.5rem`, `1080px`) with the default hero and duplicate page-title heading suppressed so `LandingHero` renders the page's sole `<h1>` (`id="_top"`).
- `[MUST]` **First viewport**: Render `LandingHero` as an asymmetric two-column editorial masthead (`minmax(0, 1.35fr) minmax(0, 0.85fr)` aligned to `end` at `>= 64rem`; single left-aligned stack below `64rem`) directly above a full-width landscape showcase frame (`max-width: 67.5rem`). Place an optional monospaced eyebrow line (preceded by a `6px` circular `var(--pl-accent)` marker dot when present) and display `<h1>` in the leading column, and the concise lead line (`max-width: 56ch`, 2–3 lines max) with primary solid and optional secondary hairline action buttons in the trailing column, keeping the top half of the showcase frame visible above the fold at `1440 × 900`.
- `[MUST]` **No top-of-page notice banners**: Never render a warning, caution, disclaimer, or informational callout banner above, inside, or immediately below the hero on an editorial landing page. Legal, provenance, or risk notices belong on dedicated reference documentation pages or in the footer.
- `[SHOULD]` (Decision — calibrated architectural transition beneath the hero) **Secondary strip**: Place `SpecStrip` directly below `LandingHero` as a seamless 4-column `1px`-hairline horizontal band separated by `1px` vertical rules (`2×2` at `40rem`–`63.99rem`, stacked single column below `40rem`).
- `[SHOULD]` (Decision — replaces floating rounded card grids) **Primary content**: Place `FeatureMatrix` below `SpecStrip` as a single outer-bordered `1px`-hairline grid with monospaced numeric indices (`01`, `02`, ...), sharp titles, concise descriptions, and subtle hover surface shift—never floating rounded boxes with colored icon tiles.
- `[SHOULD]` (Decision — replaces uniform link-card walls) **End position**: Close the landing page with `DocsDirectory`, organizing destinations into a two-column architectural index (`>= 56rem`; single column below `56rem`) of hairline-separated link rows with directional arrow translation, followed by the standard site footer.

### 3.2 Technical Documentation Page

- `[MUST]` **First viewport**: Keep the sticky frosted top bar (`4rem` at `>= 50rem`, `3.5rem` narrow) with a `1px solid var(--pl-border)` bottom hairline, left navigation sidebar (`18.75rem`) on `var(--pl-surface-1)`, centered reading column (`--sl-content-width: 48rem`), and right on-page table-of-contents rail (`>= 72rem`). Display the page's sole `<h1>` (`id="_top"`) at the top of the reading column with no hero banner.
- `[MUST]` **Primary content**: Present structured prose, ordered steps, tabbed instructions, full-width hairline tables, fenced code blocks, and understated left-rail callouts (`Aside`) inside the `48rem` measure with uniform vertical spacing.
- `[SHOULD]` (Decision — visual parity across interior documentation) **Secondary content**: When interior pages use `CardGrid` + `Card` or `LinkCard`, apply global architectural overrides that strip multi-color icon boxes and drop shadows, rendering flat `1px` hairline surfaces with monochrome icons.
- `[MUST]` **End position**: Retain standard previous/next pagination links and edit metadata in the footer without adding promotional banners or redundant landing grids.

## 4. Visual Rules

### 4.1 Typography and Numerals

- `[MUST]` Load zero external web fonts or remote font stylesheets. Use local system stacks only:
  - `--pl-font-sans`: `'Segoe UI Variable Text', 'Segoe UI', -apple-system, BlinkMacSystemFont, 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei UI', 'Noto Sans SC', sans-serif`
  - `--pl-font-mono`: `'Cascadia Code', 'Cascadia Mono', ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, 'Liberation Mono', monospace`
- `[SHOULD]` (Decision — architectural editorial type scale) Apply exact type roles across viewports:
  - Landing display `<h1>`: `clamp(2.75rem, 5.2vw, 4.35rem)`, weight `650` (fallback `700`), `line-height: 1.06`, `letter-spacing: -0.035em`, `text-wrap: balance`.
  - Documentation `<h1>`: `clamp(1.875rem, 2.8vw, 2.375rem)`, weight `650` (fallback `700`), `line-height: 1.15`, `letter-spacing: -0.03em`.
  - Section `<h2>`: `clamp(1.375rem, 2vw, 1.75rem)`, weight `600`, `line-height: 1.25`, `letter-spacing: -0.022em`.
  - Subsection `<h3>`: `1.125rem`–`1.25rem`, weight `600`, `line-height: 1.3`, `letter-spacing: -0.015em`.
  - Body text: `1rem` (`16px`), weight `400`, `line-height: 1.7`, `text-wrap: pretty`.
  - Eyebrow / technical metadata: `0.75rem` (`12px`), `--pl-font-mono`, weight `500`, uppercase, `letter-spacing: 0.08em`, `line-height: 1.4`.
  - Code block / inline code: `0.875rem` (`14px`) block / `0.8125rem` (`13px`) inline, `--pl-font-mono`, `line-height: 1.6`.
- `[MUST]` Apply `font-variant-numeric: tabular-nums` to all tables, `SpecStrip` values, `FeatureMatrix` indices, and numeric reference columns so digits align vertically.

### 4.2 Color Semantics, Themes, and Contrast

- `[MUST]` Support both **Dark** (default obsidian-carbon) and **Light** (ceramic mineral-white) themes through the host framework's `[data-theme]` toggle; never hide or remove the theme switch.
- `[MUST]` Maintain WCAG AA contrast across all interactive and static states (`>= 4.5:1` for normal text, `>= 3.0:1` for large text, rails, icons, and focus rings). In Light theme, use `--pl-accent` (`#0284c7`, `4.10:1` on white) strictly for non-text UI rails, focus rings, and icon accents, and use `--pl-accent-text` (`#0369a1`, `5.93:1` on white) for all accent text links, active nav labels, and primary solid button fills.
- `[SHOULD]` (Decision — calibrated from `src/PredatorLite.App/Resources/Theme.xaml` electric-cyan/cobalt accent harmony) Use exact theme values:
  - **Dark (`:root`)**: canvas `#070a0f`, surface-1 `#0c1119`, surface-2 `#111824`, primary ink `#f1f5f9`, body prose `#cbd5e1`, secondary ink `#94a3b8`, muted ink `#8496ad`, hairline `rgba(255, 255, 255, 0.08)`, strong hairline `rgba(255, 255, 255, 0.16)`, accent `#38bdf8`, accent-text `#38bdf8`, accent-hover `#7dd3fc`, primary button ink `#05111c`, accent wash `rgba(56, 189, 248, 0.08)`.
  - **Light (`:root[data-theme='light']`)**: canvas `#ffffff`, surface-1 `#f7f9fc`, surface-2 `#eef2f7`, primary ink `#0b1220`, body prose `#334155`, secondary ink `#475569`, muted ink `#5b6b80`, hairline `rgba(15, 23, 42, 0.10)`, strong hairline `rgba(15, 23, 42, 0.20)`, accent `#0284c7`, accent-text `#0369a1`, accent-hover `#075985`, primary button ink `#ffffff`, accent wash `rgba(2, 132, 199, 0.08)`.
  - **Status accents**: OK `#34d399` (dark) / `#15803d` (light); Caution `#fbbf24` (dark) / `#b45309` (light); Danger `#f87171` (dark) / `#dc2626` (light).
- `[SHOULD]` (Decision — controlled depth without reducing text legibility) Restrict gradients solely to a single low-intensity radial ambient wash (`rgba(56, 189, 248, 0.10)` dark / `rgba(2, 132, 199, 0.07)` light) behind the landing showcase stage; keep all interior documentation pages on a flat solid canvas.

### 4.3 Layout, Grids, Spacing, and Responsive Reflow

- `[MUST]` Enforce zero horizontal page overflow (`document.scrollWidth <= window.innerWidth`) from `390px` through `1920px`.
- `[SHOULD]` (Decision — consistent `4px` spatial rhythm) Use `clamp(3.5rem, 6vw, 5.5rem)` vertical spacing between major landing sections, `1.5rem`–`2rem` internal matrix cell padding, and `1rem`–`1.5rem` horizontal container gutters (`--sl-content-pad-x`).
- `[SHOULD]` (Decision — breakpoint schedule aligned with host `50rem` and `72rem` layout queries) Reflow grids at exact thresholds:
  - `< 40rem` (`640px`): single-column hero, 1-column `SpecStrip`, 1-column `FeatureMatrix`, 1-column `DocsDirectory`.
  - `40rem`–`63.99rem` (`640px`–`1023px`): single-column hero masthead above full-width showcase, `2×2` `SpecStrip`, 2-column `FeatureMatrix` (`>= 48rem`), 2-column `DocsDirectory` (`>= 56rem`).
  - `>= 64rem` (`1024px`): two-column asymmetric hero masthead, 4-column `SpecStrip`, `FeatureMatrix` in 2 columns (2 or 4 items) or 3 columns (multiples of 3 to avoid orphan cells), 2-column `DocsDirectory`.

### 4.4 Surfaces, Hairlines, Radii, and Elevation

- `[MUST]` Define structural boundaries with `1px solid var(--pl-border)` hairlines rather than drop shadows or saturated fills. Build `SpecStrip` and `FeatureMatrix` grids with `gap: 1px` over `background-color: var(--pl-border)` inside a `1px solid var(--pl-border)` frame so internal dividers remain an exact `1px` with zero doubled borders.
- `[SHOULD]` (Decision — crisp technical geometry) Limit corner radii to `--pl-radius-sm: 4px` (buttons, callouts, matrices, interior cards, inline badges), `--pl-radius-md: 6px` (code blocks, search inputs), and `--pl-radius-lg: 10px` (outer landing showcase bezel only).
- `[SHOULD]` (Decision — single depth focal point) Apply elevation shadow exclusively to the landing showcase bezel (`0 28px 72px -24px rgba(0, 0, 0, 0.75)` dark / `0 24px 60px -24px rgba(15, 23, 42, 0.22)` light) paired with an inset `1px` top specular edge (`inset 0 1px 0 rgba(255, 255, 255, 0.14)` dark / `inset 0 1px 0 rgba(255, 255, 255, 0.8)` light).
- `[SHOULD]` (Decision — layered translucent header) Render `header.header` on `rgba(7, 10, 15, 0.84)` (dark) or `rgba(255, 255, 255, 0.86)` (light) with `backdrop-filter: blur(12px) saturate(130%)` and a `1px solid var(--pl-border)` bottom rule.

### 4.5 Media, Icons, and Data Display

- `[MUST]` Render landing showcase images through Astro `<Image>` at full constrained widths (`widths={[720, 1080, 1395]}`, `sizes="(min-width: 72rem) 1080px, 100vw"`, `loading="eager"`, `fetchpriority="high"`) with descriptive `alt` text and preserved intrinsic aspect ratio; never downsample hero imagery to `400px`.
- `[UNCONFIRMED]` (Basis: `docs/src/assets/` currently provides dark-theme captures only; light-theme capture swaps have not been confirmed) Temporary choice `[SHOULD]` (Decision — protects bezel contrast on light canvas): mount the showcase image inside a dark `#0c1119` architectural bezel with a `1px solid var(--pl-border-strong)` rim in both themes.
- `[MUST]` Size data tables to fill the desktop reading column (`width: 100%`), scroll horizontally inside the table container when wider than the column without shrinking body font size, and align `th` and `td` identically per column. Render header rows on `var(--pl-surface-1)` with `1px solid var(--pl-border)` horizontal rules.
- `[SHOULD]` (Decision — removes colorful template noise) Render UI icons in monochrome (`currentColor` or `var(--pl-ink-secondary)`, shifting to `var(--pl-accent-text)` only on hover or active states) with zero colored tile fills or borders, overriding Starlight's default `.card .icon` boxes globally.

### 4.6 Interactive Controls and States

- `[MUST]` Show a visible keyboard focus ring (`outline: 2px solid var(--pl-accent); outline-offset: 2px`) on `:focus-visible` for every interactive control (links, buttons, sidebar entries, TOC items, directory rows, search trigger, theme selector).
- `[MUST]` Replace Starlight's solid-fill active sidebar pill on `nav.sidebar a[aria-current='page']` with a `2px solid var(--pl-accent)` inline-start rail, `background-color: var(--pl-accent-wash)`, `border-radius: 0 4px 4px 0`, `font-weight: 600`, and high-contrast text (`var(--pl-ink-primary)` dark / `var(--pl-accent-text)` light).
- `[SHOULD]` (Decision — unified interactive state grammar) Style control states consistently:
  - **Primary button**: `background: var(--pl-accent-text)`, `color: var(--pl-accent-ink)`, `height: 2.625rem`, `padding-inline: 1.125rem`, `border-radius: var(--pl-radius-sm)`, hover `var(--pl-accent-hover)`.
  - **Secondary button**: `background: transparent`, `border: 1px solid var(--pl-border-strong)`, `color: var(--pl-ink-primary)`, hover `background: var(--pl-surface-2)` + `border-color: var(--pl-accent)`.
  - **Right TOC & directory hover**: active TOC link uses a `2px solid var(--pl-accent)` left rail + `var(--pl-accent-text)`; `DocsDirectory` rows shift to `var(--pl-surface-1)` with `3px` inline-end arrow translation (`150ms ease`).
  - **Callouts (`Aside`)**: `2px` inline-start semantic rail, `1px solid var(--pl-border)` perimeter, `4px` radius, muted tinted surface (`#0c1724`/`#0b1c18`/`#1d170b`/`#211015` dark; `#f0f9ff`/`#f0fdf4`/`#fffbeb`/`#fef2f2` light).
  - **Disabled, empty, loading, and error states**: disabled controls render at `opacity: 0.45` with `cursor: not-allowed`; empty search or list panels show neutral `var(--pl-ink-secondary)` guidance inside a `1px solid var(--pl-border)` box without decorative illustrations; inline loading indicators use a restrained neutral opacity pulse (`0.4`–`1.0`); error feedback pairs `var(--pl-status-danger)` border/rail with high-contrast text (`>= 4.8:1`) and preserves prior visible state on failure.

### 4.7 Motion and Forced-Colors Accessibility

- `[MUST]` Under `@media (prefers-reduced-motion: reduce)`, disable all transitions, animations, and hover transforms (`transition: none; animation: none; transform: none`).
- `[MUST]` Under `@media (forced-colors: active)`, disable `backdrop-filter`, radial gradients, and box shadows; restore `1px solid ButtonBorder` boundaries and `Highlight`/`HighlightText` primary controls.

## 5. Available Primitives

### 5.1 Extension Boundary

- `[MUST]` **Public primitives**: Pages may use only the tokens, Astro components, and Starlight primitives listed in Sections 5.2 and 5.3. Never guess unlisted names, props, or variables.
- `[MUST]` **Extension namespace**: Custom classes and tokens must use the `pl-*` / `--pl-*` prefix exclusively. Do not introduce parallel naming systems.
- `[MUST]` **Override rules**: Page-level styles must not override the typography scale, border geometry, color semantics, or padding of published `pl-*` primitives. Shared layout or visual changes belong in `docs/src/styles/custom.css` or the owning component in `docs/src/components/`.

### 5.2 Design Tokens and Style Bindings

| Role | Implementation name or value | Source or path | Usage condition | Status |
|---|---|---|---|---|
| Canvas & surfaces | `--pl-bg`, `--pl-surface-1`, `--pl-surface-2` | `docs/src/styles/custom.css` | Page background, sidebar/cards/matrices, hover/inline-code fills | Implemented |
| Hairline borders | `--pl-border`, `--pl-border-strong` | `docs/src/styles/custom.css` | Default `1px` dividers and hover/control perimeters | Implemented |
| Ink hierarchy | `--pl-ink-primary`, `--pl-ink-body`, `--pl-ink-secondary`, `--pl-ink-muted` | `docs/src/styles/custom.css` | Headings, body prose, secondary copy, monospaced metadata labels | Implemented |
| Accent scale | `--pl-accent`, `--pl-accent-text`, `--pl-accent-hover`, `--pl-accent-ink`, `--pl-accent-wash` | `docs/src/styles/custom.css` | Rails/focus, AA text/CTAs, hover, CTA label, active nav wash | Implemented |
| Status accents | `--pl-status-ok`, `--pl-status-warn`, `--pl-status-danger` | `docs/src/styles/custom.css` | Callout rails and semantic status markers only | Implemented |
| Typography stacks | `--pl-font-sans`, `--pl-font-mono` | `docs/src/styles/custom.css` | Local system sans-serif and monospace stacks | Implemented |
| Radii | `--pl-radius-sm` (`4px`), `--pl-radius-md` (`6px`), `--pl-radius-lg` (`10px`) | `docs/src/styles/custom.css` | Controls/matrices, code/inputs, landing showcase bezel | Implemented |
| Starlight mappings | `--sl-font`, `--sl-font-mono`, `--sl-color-bg`, `--sl-color-bg-nav`, `--sl-color-bg-sidebar`, `--sl-color-bg-inline-code`, `--sl-color-white`, `--sl-color-gray-1..6`, `--sl-color-black`, `--sl-color-accent`, `--sl-color-accent-low`, `--sl-color-accent-high`, `--sl-color-text-accent`, `--sl-color-hairline`, `--sl-color-hairline-light`, `--sl-content-width` (`48rem` doc / `67.5rem` splash) | `docs/src/styles/custom.css` | Bridges `--pl-*` tokens into Starlight chrome and reading layout | Implemented |

### 5.3 Layout and UI Components

| Role | Implementation name and prop contract | Source or path | Usage condition / prohibited use | Status |
|---|---|---|---|---|
| Landing masthead + stage | `LandingHero` (`eyebrow?: string`, `title: string`, `lead: string`, `primaryAction: { label: string; href: string; external?: boolean }`, `secondaryAction?: { label: string; href: string; external?: boolean }`, `image: ImageMetadata`, `imageAlt: string`) | `docs/src/components/LandingHero.astro` | Landing top only; wraps root in `.not-content.pl-hero`; renders sole `<h1 id="_top">` and full-width `<Image>`; never on doc pages | Implemented |
| Architectural metric band | `SpecStrip` (`items: Array<{ value: string; label: string; detail?: string }>`) | `docs/src/components/SpecStrip.astro` | Immediately below `LandingHero`; wraps root in `.not-content.pl-spec-strip`; 3–4 items; never nested in cards | Implemented |
| Hairline feature matrix | `FeatureMatrix` (`eyebrow?: string`, `heading: string`, `lead?: string`, `items: Array<{ index: string; title: string; description: string }>`) | `docs/src/components/FeatureMatrix.astro` | Primary landing body; wraps root in `.not-content.pl-feature-matrix`; 4 or 6 cells; zero icon tiles | Implemented |
| Grouped link directory | `DocsDirectory` (`eyebrow?: string`, `heading: string`, `groups: Array<{ label: string; items: Array<{ title: string; description: string; href: string; badge?: string }> }>`) | `docs/src/components/DocsDirectory.astro` | Landing end section; wraps root in `.not-content.pl-docs-directory`; 2–4 groups; inline hairline tag only (never pills) | Implemented |
| Splash title suppressor | `PageTitle` (Starlight built-in override) | `docs/src/components/PageTitle.astro` | Omits default `<h1>` when `template === 'splash'`; delegates to Starlight default `PageTitle` on doc pages | Implemented |
| Interior callout | `Aside` (`type: 'note'\|'tip'\|'caution'\|'danger'`, `title?`) | `@astrojs/starlight/components` | Interior doc pages only; prohibited at top of landing pages | Implemented |
| Interior structured blocks | `Steps`, `Tabs`/`TabItem`, `FileTree`, `Card`/`CardGrid`, `LinkCard`, `Badge` | `@astrojs/starlight/components` | Interior doc pages; `.card`/`.sl-link-card` flattened globally to monochrome hairline surfaces; avoid `LinkCard` walls on landing pages | Implemented |

### 5.4 Minimal Component Usage Examples

Minimal usage examples matching the implemented component APIs (all strings and values are neutral literal placeholders):

```mdx
import LandingHero from '../../components/LandingHero.astro';
import SpecStrip from '../../components/SpecStrip.astro';
import FeatureMatrix from '../../components/FeatureMatrix.astro';
import DocsDirectory from '../../components/DocsDirectory.astro';
import showcaseImg from '../../assets/readme-en.png';

<LandingHero
  eyebrow="CATEGORY · SERIES 1.0"
  title="Primary display headline"
  lead="Concise two-line lead summary introducing the documentation scope."
  primaryAction={{ label: 'Primary Action', href: '/section-a/topic-1/' }}
  secondaryAction={{ label: 'Secondary Action', href: 'https://example.invalid', external: true }}
  image={showcaseImg}
  imageAlt="Primary application interface capture"
/>

<SpecStrip
  items={[
    { value: '12 s', label: 'Metric One', detail: 'Short qualifier' },
    { value: '0 B', label: 'Metric Two', detail: 'Short qualifier' },
    { value: '75%', label: 'Metric Three', detail: 'Short qualifier' },
    { value: '2', label: 'Metric Four', detail: 'Short qualifier' },
  ]}
/>

<FeatureMatrix
  eyebrow="SECTION LABEL"
  heading="Primary section heading"
  lead="Optional single-sentence framing statement."
  items={[
    { index: '01', title: 'First Capability', description: 'Short single-sentence explanation.' },
    { index: '02', title: 'Second Capability', description: 'Short single-sentence explanation.' },
    { index: '03', title: 'Third Capability', description: 'Short single-sentence explanation.' },
    { index: '04', title: 'Fourth Capability', description: 'Short single-sentence explanation.' },
  ]}
/>

<DocsDirectory
  eyebrow="INDEX"
  heading="Directory heading"
  groups={[
    {
      label: 'Group A',
      items: [
        { title: 'Topic One', description: 'Single-line summary of the destination.', href: '/section-a/topic-1/', badge: 'NEW' },
        { title: 'Topic Two', description: 'Single-line summary of the destination.', href: '/section-a/topic-2/' },
      ],
    },
    {
      label: 'Group B',
      items: [
        { title: 'Topic Three', description: 'Single-line summary of the destination.', href: '/section-b/topic-3/' },
        { title: 'Topic Four', description: 'Single-line summary of the destination.', href: '/section-b/topic-4/' },
      ],
    },
  ]}
/>
```

## 6. Copy and Number Formats

- `[MUST]` Write headings as concise noun or imperative phrases without trailing periods; limit button labels to 2–4 direct words (verb + object or clear destination); write help text as one action-oriented sentence and error messages as cause + next step without raw stack traces.
- `[SHOULD]` (Decision — maintains single-glance scannability across desktop and mobile) Keep landing lead text under 140 characters (2–3 lines), `FeatureMatrix` cell copy to 1–2 concise sentences, and `DocsDirectory` row descriptions to one scannable line (`<= 95` characters).
- `[MUST]` Separate numeric values from SI or unit symbols with a single space (`42 °C`, `12 s`, `120 Hz`, `1080 px`), attach `%` directly to numerals (`75%`, `100%`), format calendar dates as ISO `YYYY-MM-DD`, and format numeric or date spans with an en dash (`01`–`04`, `2026-01-01`–`2026-06-30`).
- `[MUST]` Attribute measured data to its source in adjacent caption or table columns, retain exact decimal precision and qualifiers from source material, and label missing or unverified values explicitly (`not measured`, `unsupported`, `fallback`, `unconfirmed`) rather than fabricating figures.

## 7. Anti-Patterns

- `[SHOULD]` Avoid a centered hero paired with a floating card grid as the default page structure.
- `[SHOULD]` Avoid cards nested inside cards.
- `[SHOULD]` Avoid decorative icon tiles or colored square icon backgrounds (including Starlight's default cycling colored `.card .icon` boxes).
- `[SHOULD]` Avoid font sizes, font weights, or color literals outside the Chapter 5 primitives.
- `[SHOULD]` Avoid small low-contrast text (`< 12px` or `< 4.5:1`) for primary information or table cells.
- `[SHOULD]` Avoid rounded pill labels for ordinary metadata, status annotations, or eyebrow headers; use plain monospaced text or `2px`-radius hairline inline tags.
- `[MUST]` Do not place disclaimer, warning, or informational callout banners above or immediately below the hero on an editorial landing page.
- `[MUST]` Do not keep Starlight's solid-fill active sidebar pill; active sidebar items must render the `2px` accent rail plus `--pl-accent-wash`.
- `[MUST]` Do not downsample landing showcase images to cramped hero thumbnails (`<= 400px`) or omit `.not-content` on custom landing components.

## 8. Implementation and Integration

- `[MUST]` Place all `--pl-*` tokens, `--sl-*` mappings, global Starlight overrides (frosted header, `2px` sidebar rail, TOC rail, flat monochrome `.card`/`.sl-link-card`, hairline tables, left-rail `Aside`, empty splash `.content-panel:not(:has(*)), .content-panel:has(> .sl-container:empty)` collapse, reduced-motion, and forced-colors rules), and `pl-*` layout styles in `docs/src/styles/custom.css`.
- `[MUST]` Keep all fonts local via `--pl-font-sans` and `--pl-font-mono` with zero remote font requests or external CDNs.
- `[MUST]` Bind theme switching to Starlight's `[data-theme='dark']` and `[data-theme='light']` root attribute and built-in `ThemeSelect` switcher, setting `color-scheme: dark` on `:root` and `color-scheme: light` on `:root[data-theme='light']`.
- `[MUST]` Implement `LandingHero.astro`, `SpecStrip.astro`, `FeatureMatrix.astro`, `DocsDirectory.astro`, and the `PageTitle.astro` override under `docs/src/components/`, and register `PageTitle` in Starlight's `components` overrides so `template: splash` pages emit strictly one `<h1>`.

## Glossary

| Name | Meaning |
|---|---|
| `Editorial Landing Page` | Wide non-sidebar splash page (`67.5rem`) composed of `LandingHero`, `SpecStrip`, `FeatureMatrix`, and `DocsDirectory`. |
| `Technical Documentation Page` | Three-column reading page (`48rem` measure) with sticky header, left sidebar rail, prose column, and right TOC rail. |
| `Hairline Matrix` | Bordered CSS Grid using `gap: 1px` over `var(--pl-border)` to produce exact `1px` internal rules without doubled borders. |
| `LandingHero` | Custom Astro component rendering optional eyebrow metadata, `<h1 id="_top">`, lead copy, actions, and full-width `<Image>` showcase bezel. |
| `SpecStrip` | Custom Astro component rendering a 4-column `1px`-hairline horizontal metric band. |
| `FeatureMatrix` | Custom Astro component rendering an indexed `1px`-hairline architectural grid without icon tiles. |
| `DocsDirectory` | Custom Astro component rendering grouped two-column hairline link rows with directional arrow feedback. |
| `PageTitle` | Starlight component override that omits the default `<h1>` on splash pages while preserving it on doc pages. |
| `pl-*` / `--pl-*` | Exclusive extension class and CSS custom-property namespace for this design system. |
| `not-content` | Starlight encapsulation class applied to custom component roots to block Markdown auto-spacing rules. |
