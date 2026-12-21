#!/usr/bin/env python3
"""Generate Resources/AppIcon.icon, the app's Liquid Glass icon (Icon Composer format).

A white speaker (Resources/Icon/speaker-shape.svg) with the gap under its handle cut through and three EQ
sliders on its front in orange, on an orange gradient. Minimal: one white mark, kept small in the square. Usage: scripts/make-icon.py
The result opens in Icon Composer for fine-tuning; build-app.sh compiles it with actool.
scripts/make-icons.swift renders the Windows, Linux and website icons from the same layers.
"""

import json
import os
import re

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
SOURCE = os.path.join(ROOT, "Resources/Icon/speaker-shape.svg")
OUT = os.path.join(ROOT, "Resources/AppIcon.icon")

# The source is a 1200×592 stencil: a rectangle with the speaker cut out (path 1), plus the handle gap (path 2).
outer, handle_gap = re.findall(r'<path d="([^"]+)"', open(SOURCE).read())
outline = outer[outer.index("M", 1):]  # drop the surrounding rectangle, keep the speaker outline

SCALE = 0.62
TX, TY = (1024 - 1200 * SCALE) / 2, (1024 - 592 * SCALE) / 2 + 8
K = SCALE / 0.80  # the sliders were drawn for a 0.80 speaker

ORANGE = "#FF6A0E"  # the sliders: the background's orange, at its middle


def doc(inner):
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024">{inner}</svg>'


def canvas(x, y):
    """Artwork coordinates → icon canvas."""
    return TX + x * SCALE, TY + y * SCALE


def eq_sliders():
    cx, cy = canvas(600, 345)  # centre of the speaker's front
    parts = []
    for i, knob in enumerate((-44, 50, -11)):
        x = cx + (i - 1) * 122 * K
        parts.append(f'<rect x="{x - 10 * K:.1f}" y="{cy - 105 * K:.1f}" width="{20 * K:.1f}" height="{210 * K:.1f}" '
                     f'rx="{10 * K:.1f}" fill="{ORANGE}" fill-opacity="0.45"/>')
        parts.append(f'<circle cx="{x:.1f}" cy="{cy + knob * K:.1f}" r="{33 * K:.1f}" fill="{ORANGE}"/>')
    return "".join(parts)


def main():
    os.makedirs(os.path.join(OUT, "Assets"), exist_ok=True)
    body = f'<g transform="translate({TX:.1f} {TY:.1f}) scale({SCALE})">' \
           f'<path d="{outline} {handle_gap}" fill="#FFFFFF" fill-rule="evenodd"/></g>'
    open(os.path.join(OUT, "Assets/body.svg"), "w").write(doc(body))
    open(os.path.join(OUT, "Assets/controls.svg"), "w").write(doc(eq_sliders()))

    p3 = lambda r, g, b: f"display-p3:{r:.5f},{g:.5f},{b:.5f},1.00000"
    icon = {
        "fill": {"linear-gradient": [p3(0.94, 0.56, 0.24), p3(0.93, 0.40, 0.17)]},  # sRGB #FF8A1F → #FF5A00
        "groups": [
            {"layers": [{"image-name": "controls.svg", "name": "eq", "glass": True}],
             "shadow": {"kind": "none", "opacity": 0}, "translucency": {"enabled": False, "value": 0}},
            {"layers": [{"image-name": "body.svg", "name": "speaker", "glass": True}],
             "shadow": {"kind": "neutral", "opacity": 0.25}, "translucency": {"enabled": False, "value": 0}},
        ],
        "supported-platforms": {"squares": ["macOS"]},
    }
    json.dump(icon, open(os.path.join(OUT, "icon.json"), "w"), indent=2)
    print("wrote", os.path.relpath(OUT, ROOT))


if __name__ == "__main__":
    main()
