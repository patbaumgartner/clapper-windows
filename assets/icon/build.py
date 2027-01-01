#!/usr/bin/env python3
"""Draws the Clapper icon and renders every size the project needs.

Needs rsvg-convert (librsvg2-bin) and ImageMagick. Run from anywhere: python3 assets/icon/build.py
"""
import math
import pathlib
import subprocess

# The cyan of patbaumgartner.com is #00AFE1; the tile runs from a little lighter to a little darker.
HERE = pathlib.Path(__file__).parent
REPO = HERE.parent.parent


def squircle(center, radius, exponent=5.0, steps=180):
    """A superellipse: the continuous corner that a rounded rectangle does not have."""
    points = []
    for step in range(steps):
        angle = 2 * math.pi * step / steps
        c, s = math.cos(angle), math.sin(angle)
        x = center + radius * math.copysign(abs(c) ** (2 / exponent), c)
        y = center + radius * math.copysign(abs(s) ** (2 / exponent), s)
        points.append(f"{x:.2f},{y:.2f}")
    return "M" + "L".join(points) + "Z"


def stripes(gaps, left, right, top, bottom, slant):
    """Slanted gaps that leave equal bars, with a whole bar at both ends of the clapper arm."""
    unit = (right - left - slant) / (gaps + 1 + gaps * 0.8)
    shapes = []
    for index in range(gaps):
        x = left + unit * (index + 1 + index * 0.8)
        shapes.append(f"M{x + slant:.1f},{top}h{unit * 0.8:.1f}l{-slant},{bottom - top}h{-unit * 0.8:.1f}z")
    return "".join(shapes)


def icon(small):
    """The small variant drops shadow and detail so it stays crisp at 16 to 32 pixels."""
    size = 1024
    margin = 24 if small else 84
    gaps = 2 if small else 3
    left, right = (190, 834) if small else (250, 774)
    arm_height = 150 if small else 112
    arm_top = 284 if small else 334
    body_top = arm_top + arm_height + (34 if small else 26)
    body_bottom = 826 if small else 776
    corner = 60 if small else 52
    dot = 104 if small else 78
    middle = (left + right) / 2
    dot_y = (body_top + body_bottom) / 2
    shadow = "" if small else ' filter="url(#shadow)"'
    return f"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {size} {size}" role="img" aria-label="Clapper">
  <defs>
    <linearGradient id="tile" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#22C3F0"/>
      <stop offset="1" stop-color="#0098CC"/>
    </linearGradient>
    <linearGradient id="paper" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#FFFFFF"/>
      <stop offset="1" stop-color="#EEF9FD"/>
    </linearGradient>
    <filter id="shadow" x="-20%" y="-20%" width="140%" height="150%">
      <feDropShadow dx="0" dy="14" stdDeviation="18" flood-color="#004A66" flood-opacity="0.28"/>
    </filter>
    <mask id="cut">
      <rect width="{size}" height="{size}" fill="#fff"/>
      <path d="{stripes(gaps, left, right, arm_top - 10, arm_top + arm_height + 10, 54)}" fill="#000"/>
    </mask>
  </defs>
  <path d="{squircle(size / 2, size / 2 - margin)}" fill="url(#tile)"/>
  <g{shadow}>
    <g transform="rotate(-13 {left + 30} {arm_top + arm_height})">
      <rect x="{left}" y="{arm_top}" width="{right - left}" height="{arm_height}" rx="{corner * 0.62:.0f}" fill="url(#paper)" mask="url(#cut)"/>
    </g>
    <rect x="{left}" y="{body_top}" width="{right - left}" height="{body_bottom - body_top}" rx="{corner}" fill="url(#paper)"/>
  </g>
  <circle cx="{middle}" cy="{dot_y}" r="{dot}" fill="url(#tile)"/>
</svg>
"""


def render(svg, size, target):
    target.parent.mkdir(parents=True, exist_ok=True)
    subprocess.run(["rsvg-convert", "-w", str(size), "-h", str(size), str(svg), "-o", str(target)], check=True)


def installer_side(icon_svg):
    """The tall picture on the first and last page of the Windows installer."""
    picture = HERE / ".side-icon.png"
    render(icon_svg, 260, picture)
    subprocess.run(["convert", "-size", "492x942", "gradient:#F4FCFF-#D6F2FB", str(picture), "-gravity", "center", "-composite",
                    "-strip", str(REPO / "installer/side.png")], check=True)
    picture.unlink()


def main():
    large, small = HERE / "clapper.svg", HERE / "clapper-small.svg"
    large.write_text(icon(small=False), encoding="utf-8")
    small.write_text(icon(small=True), encoding="utf-8")

    render(large, 512, HERE / "clapper-512.png")
    render(large, 128, REPO / "tools/vscode-clapper-extension/images/icon.png")

    installer_side(large)

    frames = []
    for size in (16, 20, 24, 32, 40, 48, 64, 128, 256):
        frame = HERE / f".frame-{size}.png"
        render(small if size <= 32 else large, size, frame)
        frames.append(frame)
    subprocess.run(["convert", *map(str, frames), str(REPO / "src/Clapper.App/Assets/clapper.ico")], check=True)
    for frame in frames:
        frame.unlink()


if __name__ == "__main__":
    main()
