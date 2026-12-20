# HDR video

Reported on Reddit (RTX 5070 Ti, YouTube HDR in Firefox and the Stremio app): blacks look crushed while frame generation is on, and right while it is off. Versions 1.2.0 to 1.4.0 are affected.

## What was measured

A YouTube HDR video in a Chromium browser, 3440 × 1440, Windows HDR on, "SDR content brightness" 248 nits, RTX 2080 SUPER. The window's own 16-bit picture was compared with the composed desktop, pixel by pixel, in nits.

| Channel value in the window | Frame generation off | On (1.4.0): mean in the window → on the screen | On (1.4.0): turned black |
|---|---|---|---|
| 0.01–0.02 | identical | 0.0164 → 0 | 100 % |
| 0.02–0.05 | identical | 0.0315 → 0.0059 | 92 % |
| 0.05–0.1 | identical | 0.0695 → 0.0753, all on one level | 0 % |
| 0.5–1 | identical | 0.793 → 0.794 | 0 % |
| 10–50 | identical | 22.19 → 22.17 | 0 % |

- **Not the cause: the scaling by SDR white.** Windows turns the 8-bit codes of the overlay back into light with exactly the sRGB curve the engine encodes with (largest deviation 0.1 %). Every brightness that has a code comes back.
- **The cause: 8 bits.** The first code above black is 0.075 nits here, so everything below 0.038 nits becomes black, and the next levels are 0.15 and 0.23. The limit grows with the SDR content brightness: 0.030 nits at 200, 0.073 at 480. HDR10 video has about 35 steps in that range.
- Colours outside BT.709 and everything above SDR white were cut off as well. The test window below shows it: 641 nits came out as 248.
- A 16-bit scRGB window reaches the desktop unchanged (deviation below 0.05 % from 0.01 to 890 nits).

## What changed

On a display in HDR the engine looks for HDR video in the captured frames. When it finds it:

1. Captured frames are kept as HDR10 keeps them, BT.2020 with the PQ curve in 10 bits per channel (R10G10B10A2, as much memory as before). The in-between frames are blended in this format.
2. The network still gets an SDR-looking picture, with highlights compressed instead of clipped. Only motion is read from it. The networks and compiled TensorRT files are the same.
3. The overlay changes to a 16-bit scRGB swap chain and shows the absolute brightness of the window. If it cannot, the old way is used and the status block says why.

**How HDR video is recognised.** A frame counts when 0.02 % of its pixels are brighter than 1.05 × SDR white, or have a colour outside BT.709 (a negative channel beyond 5 % of the brightest one). Six of ten frames start HDR video, and 60 seconds without any end it. Brightness alone is not enough: in about 30 seconds of the video above, no pixel was brighter than SDR white. SDR video in a browser has small negative channels too, but in two SDR test clips none was beyond 5 %.

SDR content on an HDR desktop stays on the way of 1.2.0.

## Checked after the change

A YouTube HDR video at 60 FPS in a 3440 × 1392 browser window, frame generation on (RIFE 4.6, TensorRT, 200 FPS target), the window's own picture → the screen, mean in nits:

| 0.002–0.005 | 0.01–0.02 | 0.02–0.05 | 0.05–0.1 | 0.5–1 | 10–50 | 200–400 |
|---|---|---|---|---|---|---|
| 0.0032 → 0.0031 | 0.0145 → 0.0145 | 0.0336 → 0.0335 | 0.0732 → 0.0731 | 0.744 → 0.743 | 23.14 → 23.12 | 303.2 → 302.9 |

- No shadow turned black. In a dark scene of this video 28 % of the channel values lay between 0 and 0.038 nits; the old way left none of them.
- Tolerance: half a step of 10-bit PQ, which is 6 % at 0.005 nits, 2 % at 0.1 and 0.5 % from 10 nits up. Unit tests hold it from 0 to 10,000 nits.
- SDR content is unchanged, on the HDR desktop and on an SDR display: every brightness on the screen is the window's own, within 0.2 %.
- The card needs 0.11 ms more per shown picture and 0.04 ms more per captured frame at 3440 × 1440. A 24 FPS test window ran at 200 of 200 FPS with no late frame. The 60 FPS video above showed 167 to 200 FPS.

## Limits

- Until the first highlight or wide-gamut colour appears, HDR video is treated as SDR. A black-and-white film without highlights may never show one.
- RTX Video upscaling pauses during HDR video, because the driver takes SDR pictures. FSR 1, the crops and the FPS readout work.
- Recordings are 8-bit SDR, with highlights clipped at SDR white.

To measure: `InterpolatIt.ScreenProbe --hdr-levels` and `--hdr-window --title TEXT`. `InterpolatIt.TestPattern --hdr` is the test window, and `InterpolatIt.Cli run --hdr-video never` gives the old way. The probe prints numbers only and saves no picture.
