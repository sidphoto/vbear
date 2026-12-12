# Asset pipeline: background removal (P1-e)

`tools/VBear.AssetTool` turns a flat-colour-background PNG (the Flow blue screen `#0047BB`) into a transparent PNG.
BCL only: its own PNG reader/writer on `System.IO.Compression.ZLibStream`, no image package.

## Usage

```sh
# from the repo root
dotnet run --project tools/VBear.AssetTool -c Release -- key <input...> [options]
```

Input is a PNG file or a folder (only its `.png`, not recursive). `.jpg` is never read.
A single file can override the background: `path/B02-c2.png@auto` or `path/x.png@#0CFA04`.

| Option | Default | Meaning |
| --- | --- | --- |
| `--out <dir>` | `artifacts/keyed` | Output folder. Refused if any path segment is `assets`, or if it contains an input file. |
| `--bg <#RRGGBB\|auto>` | `#0047BB` | Background colour; `auto` takes the median of the four 8x8 corner blocks. |
| `--low <n>` | 60 | RGB distance (inclusive) up to which a pixel is background. |
| `--high <n>` | 140 | Edge-band pixels farther than this from the background are solid and left untouched. |
| `--radius <n>` | 2 | Width in pixels of the soft-edge band around the background. |
| `--name`, `--tile`, `--columns` | `overview`, 320, 4 | Contact-sheet file prefix, tile size, columns. |

Output (in `--out`, `artifacts/` is git-ignored, nothing is written to `assets/`):
`<name>.png` per input, `overview-checker.png` and `overview-magenta.png` (all tiles, labelled), and `report.json`.
Moving a result into `assets/studio/builtin/keyed/<id>.png` is a separate, manual decision.

Typical runs (read-only on `raw/`):

```sh
cd assets/studio/builtin/raw
dotnet run --project ../../../../tools/VBear.AssetTool -c Release -- key . candidates/B02-c2.png@auto --out ../../../../artifacts/keyed
dotnet run --project ../../../../tools/VBear.AssetTool -c Release -- key candidates --bg auto --out ../../../../artifacts/keyed-candidates --columns 6 --tile 240 --name candidates
```

## Algorithm

1. Distance of **every** pixel to the background colour (RGB Euclidean). This is image-wide classification, not a flood fill from the border, so background trapped between chair legs is removed as well.
2. Distance <= `low` (60): alpha 0.
3. Soft edge: a pixel within `radius` pixels of the background and with distance in (`low`, `high`] gets an alpha computed by projecting its colour onto the line from the background to the nearby solid colour (average of solid pixels within 4 px). The background colour is then un-mixed from it (despill), so no blue fringe remains. If no solid neighbour exists, a linear ramp `low..high` is used.
4. Everything else is copied unchanged. A glowing V mark (about 100 from the blue, 65 or more in its dimmest opaque pixel) is not near the silhouette, and is never in the band unless it touches the background.
5. Nothing is widened to make a bad image pass. If an image is wrong, the report says so.

## report.json, per file

`backgroundHex` / `backgroundSource` (`default`, `explicit`, `corners`), `transparentRatio`, `partialRatio`, `opaqueRatio`,
`backgroundRegions`, `enclosedBackgroundRegions` (transparent regions not touching the border, such as chair gaps), `enclosedBackgroundPixels`,
`minDistanceOfOpaquePixels` (how close the closest kept pixel is to the background; the cut is 60, so a small number means a thin margin),
`glowPixels`, `glowPixelsLost`, `glowHoleHint`, `glowLostExamples` (`x,y`), `warnings`.

`glowHoleHint` is a heuristic: bright, saturated pixels away from the silhouette that lost opacity. It is `true` when at least one did.
It is a pointer to look at the image, not a proof either way. A warning appears when fewer than 20% or more than 90% of the image becomes transparent
(usually a wrong background colour).

## Known limits

- Colour distance cannot separate foreground from background if they are the same colour. A glow that fades toward the background colour loses its dimmest pixels (seen on candidate B06-c1: a 6 px hole at the V tip, flagged by `glowHoleHint`). Fix by regenerating the art, not by raising `low`.
- Safety margin of the final B06 is only 5.7 (its dimmest opaque V pixel is 65.7 from the blue), so `--low` must never be set to 66 or higher.
- Only 8-bit and 16-bit non-interlaced PNG are read; output is always 8-bit RGBA.
- AI subject segmentation would need a new package or model: proposal only, not installed.
