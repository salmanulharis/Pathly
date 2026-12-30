# Pathly brand

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../brand/pathly-logo-dark.svg">
  <img src="../brand/pathly-logo-light.svg" alt="Pathly" height="70">
</picture>

## The idea
Every Windows path contains a backslash, and every web address contains a slash. Side by side they form a check mark, and checking paths is what Pathly does. The letter y in the name repeats the two strokes.

## Files
| File | Use |
|---|---|
| `brand/pathly-icon.svg`, `pathly-icon-512.png` | The icon on its own: program, avatar, store pages |
| `brand/pathly-logo-light.svg`, `-dark.svg` | Icon and name, for light and dark backgrounds |
| `brand/pathly-mark-light.svg`, `-dark.svg` | The two strokes without the tile |
| `src/Pathly/Assets/Pathly.ico` | Windows icon, 16 to 256 pixels. Small sizes are drawn with thicker strokes and a wider gap. |
| `website/assets/favicon.*`, `apple-touch-icon.png` | Browser icons |
| `website/assets/social-card.png` | Preview of shared links, made from `brand/social-card.html` |

`python brand/build.py` draws all of them except the social card. Change the coordinates there, never a single file.

## Rules
- Keep free space around the logo of at least a quarter of the icon's height.
- Smallest sizes: icon 16 pixels, logo 24 pixels high.
- Don't recolour, tilt, outline or shade it, and don't rebuild it from typed slashes.
- The product is called **Pathly**, with a capital P.

## Colours
The app (`src/Pathly/Themes`) and the website (`website/style.css`) use the same values.

| Role | Light | Dark |
|---|---|---|
| Background | `#F8FAFC` | `#101318` |
| Surface | `#FFFFFF` | `#191D24` |
| Line | `#D7DEE8` | `#2B323D` |
| Text | `#0F172A` | `#E8ECF2` |
| Secondary text | `#475569` | `#9BA8BA` |
| Accent, for buttons and the icon | `#2563EB` | `#2563EB` |
| Accent text and links | `#1D4ED8` | `#8AB0FF` |
| Selected | `#E6EEFE` | `#1D3054` |
| Success, warning, error (app) | `#147A3A` `#AB4F09` `#CD2323` | `#4ADE80` `#FBBF24` `#F98080` |

The first stroke of the icon is `#A8C4FF`, the second is white.

## Type
Segoe UI Variable, or Segoe UI, as in Windows itself. Other systems use their own interface font. Paths and code use Cascadia Mono or Consolas. No fonts are downloaded.

## Words
Plain and exact. Say what happens to real files and what only changes the list. Promise only what Windows guarantees.
