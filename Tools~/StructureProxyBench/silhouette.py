"""Silhouette comparison of far-LOD proxies against their source, offline.

Every mesh is projected orthographically from the same views, framed by the
SOURCE bounds so a proxy that grows or shrinks shows as error. For each view
the source and the candidate coverage masks are compared:

  miss   - source pixels the candidate does not cover (lost silhouette / holes)
  extra  - candidate pixels outside the source silhouette (bloat)
  error  - (miss + extra) / source pixels
  hausd  - symmetric Hausdorff distance between the two masks, in pixels

The object's largest projected extent is `--pixels` wide (64 = the intended
far-LOD footprint, see Documentation~/LOD_FAR_SCREEN_FOOTPRINT.md). Masks are
rasterized 4x supersampled and box-filtered, a pixel counts when half covered.

Inputs: .npz (vertices+origin, faces, or world `triangles` (F,3,3)) and the raw
.bin layout (int32 vertexCount, int32 indexCount, float32 positions, int32
indices) and .obj. Usage:

  python silhouette.py SOURCE CANDIDATE [CANDIDATE ...] [--pixels 64 256] [--json OUT]
"""
import argparse
import json
import math
import struct
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import distance_transform_edt

SUPERSAMPLE = 4


def load(path):
    path = Path(path)
    if path.suffix == '.bin':
        data = path.read_bytes()
        vc, ic = struct.unpack('<ii', data[:8])
        v = np.frombuffer(data, '<f4', vc * 3, 8).reshape(-1, 3).astype(np.float64)
        i = np.frombuffer(data, '<i4', ic, 8 + vc * 12).reshape(-1, 3)
        return v[i]
    if path.suffix == '.obj':
        verts, faces = [], []
        for line in path.read_text().splitlines():
            parts = line.split()
            if not parts:
                continue
            if parts[0] == 'v':
                verts.append([float(x) for x in parts[1:4]])
            elif parts[0] == 'f':
                idx = [int(p.split('/')[0]) - 1 for p in parts[1:]]
                for k in range(1, len(idx) - 1):
                    faces.append([idx[0], idx[k], idx[k + 1]])
        return np.asarray(verts)[np.asarray(faces)]
    z = np.load(path)
    origin = z['origin'] if 'origin' in z else np.zeros(3)
    if 'triangles' in z:
        tris = z['triangles'].astype(np.float64)
        # Fixtures store world triangles; detect local ones by the vertex array.
        if 'vertices' in z and 'faces' in z:
            return (z['vertices'] + origin)[z['faces']]
        return tris
    return (z['vertices'] + origin)[z['faces']]


def views():
    """8 azimuths x elevations 0/20/45 degrees, plus straight down (Y up)."""
    out = []
    for elevation in (0, 20, 45):
        for azimuth in range(0, 360, 45):
            out.append((azimuth, elevation))
    out.append((0, 90))
    return out


def basis(azimuth, elevation):
    a, e = math.radians(azimuth), math.radians(elevation)
    forward = np.array([math.sin(a) * math.cos(e), -math.sin(e), math.cos(a) * math.cos(e)])
    up = np.array([0.0, 1.0, 0.0]) if elevation < 89 else np.array([math.sin(a), 0.0, math.cos(a)])
    right = np.cross(up, forward)
    right /= np.linalg.norm(right)
    true_up = np.cross(forward, right)
    return right, true_up


class Frame:
    """One view framed by the source triangles."""

    def __init__(self, source_tris, azimuth, elevation, pixels):
        self.right, self.up = basis(azimuth, elevation)
        pts = source_tris.reshape(-1, 3)
        u, v = pts @ self.right, pts @ self.up
        self.u0, self.v0 = u.min(), v.min()
        extent = max(u.max() - self.u0, v.max() - self.v0)
        pad = 2
        self.scale = (pixels - 2 * pad) / extent
        self.pad = pad
        self.width = int(math.ceil((u.max() - self.u0) * self.scale)) + 2 * pad
        self.height = int(math.ceil((v.max() - self.v0) * self.scale)) + 2 * pad
        # Candidates may grow past the source; give them room to show as extra.
        self.margin = pixels // 4

    def mask(self, tris):
        s = SUPERSAMPLE
        w, h = (self.width + 2 * self.margin) * s, (self.height + 2 * self.margin) * s
        image = Image.new('L', (w, h), 0)
        draw = ImageDraw.Draw(image)
        u = (tris @ self.right - self.u0) * self.scale + self.pad + self.margin
        v = (tris @ self.up - self.v0) * self.scale + self.pad + self.margin
        u, v = u * s, (h / s - v) * s
        for tu, tv in zip(u, v):
            draw.polygon([(tu[0], tv[0]), (tu[1], tv[1]), (tu[2], tv[2])], fill=255)
        a = np.asarray(image, dtype=np.float32) / 255.0
        a = a.reshape(h // s, s, w // s, s).mean(axis=(1, 3))
        return a >= 0.5


def hausdorff(a, b):
    if not a.any() or not b.any():
        return float('inf')
    da = distance_transform_edt(~a)
    db = distance_transform_edt(~b)
    return float(max(db[a].max(), da[b].max()))


def compare(source_tris, candidates, pixels, keep_masks=None):
    result = {name: [] for name in candidates}
    for azimuth, elevation in views():
        frame = Frame(source_tris, azimuth, elevation, pixels)
        reference = frame.mask(source_tris)
        area = reference.sum()
        if keep_masks is not None:
            keep_masks.setdefault('source', []).append(reference)
        for name, tris in candidates.items():
            m = frame.mask(tris)
            if keep_masks is not None:
                keep_masks.setdefault(name, []).append(m)
            miss = int((reference & ~m).sum())
            extra = int((m & ~reference).sum())
            result[name].append({'azimuth': azimuth, 'elevation': elevation,
                                 'miss': miss / area, 'extra': extra / area,
                                 'error': (miss + extra) / area, 'hausdorff': hausdorff(reference, m)})
    return result


def summarize(per_view):
    err = [r['error'] for r in per_view]
    worst = max(per_view, key=lambda r: r['error'])
    return {'meanError': float(np.mean(err)), 'maxError': float(max(err)),
            'meanMiss': float(np.mean([r['miss'] for r in per_view])),
            'meanExtra': float(np.mean([r['extra'] for r in per_view])),
            'maxHausdorffPx': float(max(r['hausdorff'] for r in per_view)),
            'worstView': f"az{worst['azimuth']} el{worst['elevation']}"}


def contact_sheet(masks, path):
    """Rows: meshes; columns: views. Source silhouette gray, miss red, extra blue."""
    names = list(masks)
    ref = masks['source']
    tiles = []
    for name in names:
        row = []
        for k, m in enumerate(masks[name]):
            r = ref[k]
            img = np.full(r.shape + (3,), 255, np.uint8)
            img[r & m] = (150, 150, 150)
            img[r & ~m] = (220, 40, 40)
            img[m & ~r] = (40, 90, 220)
            row.append(img)
        h = max(t.shape[0] for t in row)
        row = [np.pad(t, ((0, h - t.shape[0]), (0, 2), (0, 0)), constant_values=255) for t in row]
        tiles.append(np.concatenate(row, axis=1))
    w = max(t.shape[1] for t in tiles)
    tiles = [np.pad(t, ((0, 2), (0, w - t.shape[1]), (0, 0)), constant_values=255) for t in tiles]
    Image.fromarray(np.concatenate(tiles, axis=0)).save(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('source')
    parser.add_argument('candidates', nargs='+')
    parser.add_argument('--pixels', type=int, nargs='+', default=[64, 256])
    parser.add_argument('--json')
    parser.add_argument('--sheet', help='PNG contact sheet at the first --pixels size')
    args = parser.parse_args()
    source = load(args.source)
    candidates = {Path(c).stem: load(c) for c in args.candidates}
    report = {'source': args.source, 'sourceTriangles': len(source), 'views': len(views()), 'results': {}}
    for pixels in args.pixels:
        masks = {} if args.sheet and pixels == args.pixels[0] else None
        per = compare(source, candidates, pixels, masks)
        if masks is not None:
            contact_sheet(masks, args.sheet)
        for name, rows in per.items():
            entry = report['results'].setdefault(name, {'triangles': len(candidates[name])})
            entry[f'{pixels}px'] = summarize(rows)
    print(f"source {Path(args.source).name}: {len(source)} triangles, {len(views())} views")
    for name, entry in report['results'].items():
        line = f"{name:40s} {entry['triangles']:7d} tris"
        for pixels in args.pixels:
            s = entry[f'{pixels}px']
            line += (f" | {pixels}px err {s['meanError']*100:5.2f}% (max {s['maxError']*100:5.2f}%,"
                     f" miss {s['meanMiss']*100:4.2f} extra {s['meanExtra']*100:4.2f}) H {s['maxHausdorffPx']:.1f}px")
        print(line)
    if args.json:
        Path(args.json).write_text(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
