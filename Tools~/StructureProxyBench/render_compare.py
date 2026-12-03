"""Shaded side-by-side renders of a source and its proxies, for people to look at.

  python render_compare.py MODEL_DIR OUT.png VARIANT [VARIANT ...] [--size 320]

Columns: source then each variant (MODEL_DIR/<variant>.bin); rows: two
three-quarter views. Orthographic, painter's algorithm, headlight plus sky
shading. Titles give the triangle count.
"""
import argparse
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

import silhouette

VIEWS = [(35, 20), (215, 20)]
LIGHT = np.array([0.4, 0.8, 0.45]) / np.linalg.norm([0.4, 0.8, 0.45])


def render(tris, frame_tris, azimuth, elevation, size):
    right, up = silhouette.basis(azimuth, elevation)
    forward = np.cross(right, up)
    pts = frame_tris.reshape(-1, 3)
    u, v = pts @ right, pts @ up
    u0, v0 = u.min(), v.min()
    scale = (size * 0.9) / max(u.max() - u0, v.max() - v0)
    ou = (size - (u.max() - u0) * scale) / 2
    ov = (size - (v.max() - v0) * scale) / 2
    image = Image.new('RGB', (size, size), (245, 245, 245))
    draw = ImageDraw.Draw(image)
    n = np.cross(tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0])
    n /= np.maximum(np.linalg.norm(n, axis=1), 1e-12)[:, None]
    n = np.where((n @ forward)[:, None] > 0, -n, n)  # two-sided
    shade = 0.35 + 0.65 * np.clip(n @ LIGHT, 0, 1)
    depth = (tris.mean(1) @ forward)
    for k in np.argsort(-depth):
        t = tris[k]
        pu = (t @ right - u0) * scale + ou
        pv = size - ((t @ up - v0) * scale + ov)
        c = int(70 + 170 * shade[k])
        draw.polygon(list(zip(pu, pv)), fill=(c, int(c * 0.97), int(c * 0.92)))
    return image


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('model_dir', type=Path)
    parser.add_argument('output')
    parser.add_argument('variants', nargs='+')
    parser.add_argument('--size', type=int, default=320)
    args = parser.parse_args()
    source = silhouette.load(args.model_dir / 'source.bin')
    meshes = [('source', source)] + [(v, silhouette.load(args.model_dir / f'{v}.bin'))
                                     for v in args.variants if (args.model_dir / f'{v}.bin').exists()]
    size, title = args.size, 22
    sheet = Image.new('RGB', (size * len(meshes), (size * len(VIEWS)) + title), 'white')
    draw = ImageDraw.Draw(sheet)
    try:
        font = ImageFont.truetype('arial.ttf', 15)
    except OSError:
        font = ImageFont.load_default()
    for col, (name, tris) in enumerate(meshes):
        draw.text((col * size + 6, 3), f'{name}  ({len(tris)} tris)', fill='black', font=font)
        for row, (az, el) in enumerate(VIEWS):
            sheet.paste(render(tris, source, az, el, size), (col * size, title + row * size))
    sheet.save(args.output)


if __name__ == '__main__':
    main()
