# FlowRate Server identity assets

The selected server identity: the mark of the client, headphones with sound bars, on a simple rounded cube, with accent color `#6C63FF`. The icon has no caption, cables, panels or indicators.

`svg/app-icon.svg` and `svg/favicon.svg` are copied to `src/Web/admin-panel/public/` for the browser panel, and the README of the repository shows the wordmarks.

## Files and uses

| Asset | Use |
| --- | --- |
| `svg/app-icon.svg` | White rounded cube on a rounded purple tile |
| `svg/app-icon-square.svg` | Full square tile for consumers that apply their own mask |
| `svg/mark-purple.svg` | Transparent purple cube |
| `svg/mark-white.svg`, `svg/mark-dark.svg` | Transparent monochrome outlines for dark and light backgrounds |
| `svg/tray-purple.svg`, `svg/tray-white.svg`, `svg/tray-dark.svg` | Compact cube and thicker headphones for small sizes |
| `svg/favicon.svg` | Compact white cube on a purple browser tile, also the app icon of 16, 24 and 32 px |
| `svg/wordmark-on-light.svg`, `svg/wordmark-on-dark.svg` | Horizontal logo with outlined FlowRate lettering and SERVER below the name |
| `flowrate.ico` | Windows icon with 16, 24, 32, 48, 64, 128 and 256 px frames |
| `favicon.ico` | Browser favicon with 16, 32 and 48 px frames |
| `png/` | Raster exports matching the SVG artwork |
| `Android/` | Native launcher resources, supplied for parity with the client kit |
| `preview.svg`, `preview.png` | Comparison sheet on light and dark backgrounds |
| `build.py` | Self-contained local builder |

App PNG sizes: 16, 24, 32, 48, 64, 128, 256, 512 and 1024 px. Square app icon: 1024 px. Transparent marks: 64, 128, 256 and 512 px. Tray: 16, 20, 24, 32 and 48 px. Favicon: 16, 32 and 48 px. Horizontal logos: 1700 × 512 px.

Android resources include legacy launcher PNGs for mdpi through xxxhdpi, native adaptive foreground and background, and an inline monochrome vector for themed icons. They are not linked to any application project. The square app SVG is an ordinary square export, not an Android adaptive resource.

All SVGs use explicit colors and self-contained paths and shapes. Lettering is outlined. Every SVG is exported as absolute paths with explicit styles, without nested transforms or inherited colors. They require no installed fonts, linked images, scripts, masks or clipping paths. Preview backgrounds belong to the comparison sheet only.

## Rebuild

From the server repository root:

```sh
/usr/bin/python3 assets/AppIcons/RoundedCube/build.py
```

Requires PyGObject with Rsvg 2.0, Pycairo, Pillow and Noto Sans Bold for outlining the wordmark. The builder contains all artwork and does not depend on client files or temporary experiment folders.

The builder checks that every SVG, Android XML, PNG and ICO can be read.
