# KommasKorrektus – Logo

The comma with the professor's hat of the web app (`src/KommasKorrektus/wwwroot/favicon.svg`): the comma that knows where it belongs.
On the violet of the web app, the hat with a golden band, two golden sparkles.

| Colour | Value | Use |
|---|---|---|
| Accent | **#A43BD0** | the accent of the app and of the web app, white text on it 5.1 : 1 |
| Tile gradient | **#C46AEA → #7C25A8** | the tile |
| Gold | **#F2C94C** | hat band, sparkles |
| Dark violet | **#4A1466** | cloud badge |

| File | Detail level | Use |
|---|---|---|
| `logo-icon.svg` | full (48 px and up): comma, hat with band, two sparkles, a soft shadow | app icon (Windows .ico from 48 px, macOS .icns), windows, About |
| `logo-small.svg` | reduced (16–32 px): full-bleed tile, the comma and its hat larger, no band, no sparkles | favicon, small .ico sizes, task bar, Windows tray |
| `logo-tray.svg` | one colour, no tile: the comma and its hat | macOS menu bar (template image, the system colours it) |
| `logo-cloud.svg` | full, full-bleed tile with a cloud badge | home screens and MatCloud (also maskable): `png/kommaskorrektus-cloud-*.png` |
| `logo-full.svg` | icon and word mark „Kommas**Korrektus**“ | README, headers |

`png/` holds every rendered size. Render again after a change of an SVG:

```
cd desktop/tools && npm install && node render-icons.js
```

The script renders with the installed Microsoft Edge (headless) and also writes `src/KommasKorrektus.Desktop/Assets/*`
(`kommaskorrektus.ico`, the tray icons, the logos). The macOS variants `png/kommaskorrektus-mac-*.png` keep the margin Apple asks
for around the tile; `scripts/package-macos.sh` builds the `.icns` from them. MatCloud has a copy of the logo in
`src/MatCloud/wwwroot/img/apps/kommaskorrektus*` (the app id `komma`).
