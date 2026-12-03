# flock's logo

A shepherd's crook bent into a lowercase f: flock looks after the herd rather than fencing it in.
The wordmark is the crook followed by "lock" in Nunito ExtraBold (SIL Open Font License), outlined,
so no file here needs a font.

| File | Use |
| --- | --- |
| `flock-logo.svg` | Wordmark on light backgrounds |
| `flock-logo-dark.svg` | Wordmark on dark backgrounds |
| `flock-mark.svg` | The crook on its green tile: avatars, app icons, social cards |
| `flock-mark-mono.svg` | The crook alone in `currentColor`, for one-colour print and UI |

The favicon set lives in `web/public`: `favicon.svg` (its tile lightens on dark tab bars),
`favicon.ico` (16, 32 and 48 px), `apple-touch-icon.png` (180 px, full-bleed), and the web
manifest's 192, 512 and maskable 512 px PNGs. In the app the wordmark is
`web/src/components/FlockMark.vue`, coloured by the theme.

## Colours

| | Light | Dark |
| --- | --- | --- |
| Crook (pasture green, emerald) | `#047857` | `#34d399` |
| Tile | `#047857` | `#059669` |
| Lettering | `#0b1f17` | `#e8f5ee` |

## Using it

- Leave clear space around the logo at least the width of the crook's hook.
- Use the tile below 24 px; the wordmark needs at least 80 px of width.
- Don't recolour the crook outside the greens above, stretch it, or set "flock" in another typeface
  beside the mark.
