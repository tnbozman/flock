# flock's logo

The head count: five sheep seen from above, walking in a tick. It is the approved herd, with the
newest arrival in mint. The wordmark is "flock" in Outfit SemiBold (SIL Open Font License),
outlined, so no file here needs a font.

| File | Use |
| --- | --- |
| `flock-logo.svg` | Tile and wordmark on light backgrounds |
| `flock-logo-dark.svg` | Tile and wordmark on dark backgrounds |
| `flock-mark.svg` | The herd on its green tile: avatars, app icons, social cards |
| `flock-mark-mono.svg` | The herd alone in `currentColor`, for one-colour print and UI |

The favicon set lives in `web/public`: `favicon.svg` (its tile lightens on dark tab bars),
`favicon.ico` (16, 32 and 48 px), `apple-touch-icon.png` (180 px, full-bleed), and the web
manifest's 192, 512 and maskable 512 px PNGs. In the app the logo is
`web/src/components/FlockMark.vue`, coloured by the theme.

## Colours

| | Light | Dark |
| --- | --- | --- |
| Tile (pasture green, emerald) | `#047857` | `#059669` |
| The herd | `#ffffff` | `#ffffff` |
| The newest arrival (mint) | `#6ee7b7` | `#a7f3d0` |
| Lettering | `#0b1f17` | `#e8f5ee` |

## Using it

- Leave clear space around the logo at least a quarter of the tile's width.
- Use the tile alone below 24 px; the full logo needs at least 96 px of width.
- Keep the herd in white with one mint sheep at the head; don't recolour, reorder or stretch it,
  or set "flock" in another typeface beside the tile.
