"""Experimental top-down far-LOD proxy: height map -> height regions -> prisms.

The source is seen from above as a height map (highest surface per cell). Cells
of similar height form regions; every region outline is simplified to the far
footprint's pixel size and extruded from the ground to its height. A building
becomes a few stacked prisms, with roof slopes optionally kept as one plane per
region (--roof-planes). Output is a raw .bin in the source's space.

  python extrude_proxy.py SOURCE.bin OUT.bin [--cells 160] [--levels 1.0]
      [--tolerance-px 1.0] [--pixels 64] [--roof-planes]
"""
import argparse
import struct
from pathlib import Path

import numpy as np
import shapely
import shapely.geometry.polygon
from scipy import ndimage
from shapely.geometry import MultiPolygon, Polygon

import silhouette

UP = 1  # Y up, as captured


def plane_labels(tris, angle_deg=5.0, offset=0.25):
    """Group triangles by supporting plane: binned normal direction and plane offset."""
    n = np.cross(tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0])
    length = np.linalg.norm(n, axis=1)
    n = n / np.maximum(length, 1e-12)[:, None]
    step = np.radians(angle_deg)
    theta = np.round(np.arccos(np.clip(n[:, 1], -1, 1)) / step)
    phi = np.round(np.arctan2(n[:, 2], n[:, 0]) / step)
    phi = np.where(theta == 0, 0, phi)
    d = np.round((n * tris[:, 0]).sum(1) / offset)
    _, labels = np.unique(np.c_[theta, phi, d], axis=0, return_inverse=True)
    return labels.ravel()


def height_map(tris, cell, labels=None):
    """Max/min surface height per top-down cell, by dense area-weighted sampling."""
    p = tris.reshape(-1, 3)
    lo, hi = p.min(0), p.max(0)
    nx = int(np.ceil((hi[0] - lo[0]) / cell)) + 1
    nz = int(np.ceil((hi[2] - lo[2]) / cell)) + 1
    top = np.full((nx, nz), -np.inf)
    bottom = np.full((nx, nz), np.inf)
    owner = np.full((nx, nz), -1)
    tri_ids = np.arange(len(tris))
    a, b, c = tris[:, 0], tris[:, 1], tris[:, 2]
    # Samples per triangle: enough that no cell inside its footprint is skipped.
    ab = np.linalg.norm(b - a, axis=1)
    ac = np.linalg.norm(c - a, axis=1)
    steps = np.clip(np.ceil(np.maximum(ab, ac) / (cell * 0.5)), 1, 400).astype(int)
    for n in np.unique(steps):
        sel = steps == n
        u, v = np.meshgrid(np.arange(n + 1), np.arange(n + 1), indexing='ij')
        keep = u + v <= n
        u, v = u[keep] / n, v[keep] / n
        pts = a[sel, None] + (b[sel] - a[sel])[:, None] * u[None, :, None] + (c[sel] - a[sel])[:, None] * v[None, :, None]
        pts = pts.reshape(-1, 3)
        ix = ((pts[:, 0] - lo[0]) / cell).astype(int)
        iz = ((pts[:, 2] - lo[2]) / cell).astype(int)
        np.maximum.at(top, (ix, iz), pts[:, UP])
        np.minimum.at(bottom, (ix, iz), pts[:, UP])
        if labels is not None:
            ids = np.repeat(tri_ids[sel], len(u))
            hit = pts[:, UP] >= top[ix, iz] - 1e-6
            owner[ix[hit], iz[hit]] = labels[ids[hit]]
    return top, bottom, lo, cell, owner


def regions(top, bottom, level_step, min_cells):
    """Label cells by quantized (top, bottom) height; tiny regions merge into a neighbour."""
    occupied = np.isfinite(top)
    key = np.full(top.shape, -1, np.int64)
    qt = np.round(top[occupied] / level_step).astype(np.int64)
    qb = np.round(bottom[occupied] / level_step).astype(np.int64)
    key[occupied] = (qt - qt.min()) * 100000 + (qb - qb.min())
    labels = np.zeros(top.shape, int)
    count = 0
    for level in np.unique(key[occupied]):
        comp, n = ndimage.label(key == level)
        for k in range(1, n + 1):
            count += 1
            labels[comp == k] = count
    # Merge small regions into the neighbour sharing most border, repeatedly.
    changed = True
    while changed:
        changed = False
        sizes = np.bincount(labels.ravel())
        for k in np.argsort(sizes):
            if k == 0 or sizes[k] == 0 or sizes[k] >= min_cells:
                continue
            mask = labels == k
            ring = ndimage.binary_dilation(mask) & ~mask & (labels > 0)
            if not ring.any():
                continue
            neighbours, votes = np.unique(labels[ring], return_counts=True)
            labels[mask] = neighbours[np.argmax(votes)]
            changed = True
            break
    return labels


def slope_regions(top, bottom, cell, height_tol, slope_step, min_cells):
    """Roof-plane regions: neighbours join when their surface slope matches (binned) and
    the height step between them is what that slope predicts, within height_tol; the
    bottom must be continuous too. Tiny regions then merge as in regions()."""
    occupied = np.isfinite(top)
    filled = np.where(occupied, top, np.nan)
    med = ndimage.generic_filter(np.nan_to_num(filled, nan=-1e9), np.median, size=3)
    med = np.where(occupied, np.where(med < -1e8, top, med), np.nan)
    gx, gz = np.gradient(np.nan_to_num(med, nan=0.0), cell)
    gx = np.where(occupied, gx, 0); gz = np.where(occupied, gz, 0)
    bx, bz = np.round(gx / slope_step), np.round(gz / slope_step)
    nx, nz = top.shape
    parent = np.arange(nx * nz)

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    for dx, dz in ((1, 0), (0, 1)):
        a = occupied[:nx - dx, :nz - dz] & occupied[dx:, dz:]
        same = a & (bx[:nx - dx, :nz - dz] == bx[dx:, dz:]) & (bz[:nx - dx, :nz - dz] == bz[dx:, dz:])
        slope = (bx[:nx - dx, :nz - dz] if dx else bz[:nx - dx, :nz - dz]) * slope_step
        dh = top[dx:, dz:] - top[:nx - dx, :nz - dz]
        ok = same & (np.abs(dh - slope * cell) <= height_tol) & (np.abs(bottom[dx:, dz:] - bottom[:nx - dx, :nz - dz]) <= height_tol)
        xs, zs = np.nonzero(ok)
        for x0, z0 in zip(xs, zs):
            i, j = find(x0 * nz + z0), find((x0 + dx) * nz + z0 + dz)
            if i != j:
                parent[max(i, j)] = min(i, j)
    roots = np.array([find(i) for i in range(nx * nz)]).reshape(nx, nz)
    labels = np.zeros(top.shape, int)
    _, inv = np.unique(roots[occupied], return_inverse=True)
    labels[occupied] = inv + 1
    return merge_small(labels, min_cells)


def source_regions(top, bottom, owner, height_tol, min_cells):
    """Cells whose highest surface lies on the same source plane (and bottom level)
    form one region per connected component."""
    occupied = np.isfinite(top)
    qb = np.round(np.where(occupied, bottom, 0) / height_tol).astype(np.int64)
    key = np.where(occupied, owner.astype(np.int64) * 1000003 + (qb - qb.min()), -1)
    labels = np.zeros(top.shape, int)
    count = 0
    for value in np.unique(key[occupied]):
        comp, n = ndimage.label(key == value)
        labels[comp > 0] = comp[comp > 0] + count
        count += n
    return merge_small(labels, min_cells)


def merge_small(labels, min_cells):
    changed = True
    while changed:
        changed = False
        sizes = np.bincount(labels.ravel())
        for k in np.argsort(sizes):
            if k == 0 or sizes[k] == 0 or sizes[k] >= min_cells:
                continue
            mask = labels == k
            ring = ndimage.binary_dilation(mask) & ~mask & (labels > 0)
            if not ring.any():
                continue
            neighbours, votes = np.unique(labels[ring], return_counts=True)
            labels[mask] = neighbours[np.argmax(votes)]
            changed = True
            break
    return labels


def outline(mask, lo, cell):
    """Union of the region's cell squares as a polygon in world XZ."""
    xs, zs = np.nonzero(mask)
    boxes = shapely.box(lo[0] + xs * cell, lo[2] + zs * cell, lo[0] + (xs + 1) * cell, lo[2] + (zs + 1) * cell)
    return shapely.union_all(boxes)


def prism(poly, base, height_of, cap_bottom=True, wall_hidden=None):
    """Triangles of an extruded polygon; height_of(x, z) gives the top height.
    cap_bottom=False drops the floor (a prism standing on the ground); wall_hidden
    (x0, z0, x1, z1) -> bool drops walls a neighbouring prism covers."""
    tris = []
    for tri in shapely.constrained_delaunay_triangles(poly).geoms:
        pts = list(tri.exterior.coords)[:3]
        top = [(x, height_of(x, z), z) for x, z in pts]
        tris.append(top)
        if cap_bottom:
            tris.append([(x, base, z) for x, z in pts][::-1])
    rings = [poly.exterior] + list(poly.interiors)
    for ring in rings:
        coords = list(ring.coords)
        for (x0, z0), (x1, z1) in zip(coords[:-1], coords[1:]):
            if wall_hidden is not None and wall_hidden(x0, z0, x1, z1):
                continue
            h0, h1 = height_of(x0, z0), height_of(x1, z1)
            tris.append([(x0, base, z0), (x1, base, z1), (x1, h1, z1)])
            tris.append([(x0, base, z0), (x1, h1, z1), (x0, h0, z0)])
    return tris


def build(tris, cells=160, level_step=1.0, tolerance_px=1.0, pixels=64, roof_planes=False, min_area_px=1.0, use_bottom=True, slopes=False, slope_step=0.15):
    p = tris.reshape(-1, 3)
    lo, hi = p.min(0), p.max(0)
    extent = max(hi[0] - lo[0], hi[2] - lo[2], hi[UP] - lo[UP])
    cell = max(hi[0] - lo[0], hi[2] - lo[2]) / cells
    owner_labels = plane_labels(tris) if slopes == 'source' else None
    top, bottom, lo, cell, owner = height_map(tris, cell, owner_labels)
    px = extent / pixels  # one far-footprint pixel in world units
    min_cells = max(1, int(round(min_area_px * (px / cell) ** 2)))
    if slopes == 'source':
        labels = source_regions(top, bottom, owner, level_step, min_cells)
    elif slopes:
        labels = slope_regions(top, bottom, cell, level_step, slope_step, min_cells)
    else:
        labels = regions(top, bottom, level_step, min_cells)
    out = []
    tops, bases = {}, {}
    for k in np.unique(labels):
        if k:
            m = labels == k
            tops[k] = float(np.percentile(top[m], 10))
            bases[k] = float(np.percentile(bottom[m], 10)) if use_bottom else lo[UP]
    ground = lo[UP] + px * 0.5

    def label_at(x, z):
        i, j = int((x - lo[0]) / cell), int((z - lo[2]) / cell)
        if 0 <= i < labels.shape[0] and 0 <= j < labels.shape[1]:
            return labels[i, j]
        return 0

    for k in np.unique(labels):
        if k == 0:
            continue
        mask = labels == k
        poly = outline(mask, lo, cell).simplify(tolerance_px * px, preserve_topology=True)
        polys = list(poly.geoms) if isinstance(poly, MultiPolygon) else [poly]
        heights = top[mask]
        base = float(np.percentile(bottom[mask], 10)) if use_bottom else lo[UP]
        if roof_planes:
            xs, zs = np.nonzero(mask)
            A = np.c_[lo[0] + (xs + .5) * cell, lo[2] + (zs + .5) * cell, np.ones(len(xs))]
            coef, *_ = np.linalg.lstsq(A, heights, rcond=None)
            hmin, hmax = heights.min(), heights.max()
            height_of = lambda x, z, c=coef, a=hmin, b=hmax: float(np.clip(c[0] * x + c[1] * z + c[2], a, b))
        else:
            h = float(np.percentile(heights, 90))
            height_of = lambda x, z, h=h: h
        for poly in polys:
            if poly.is_empty or poly.area < (px * px) * min_area_px:
                continue
            poly = poly.buffer(0)
            if poly.is_empty:
                continue
            if not poly.exterior.is_ccw:
                poly = shapely.geometry.polygon.orient(poly, 1.0)

            def hidden(x0, z0, x1, z1, k=k, base=base, hmax=float(heights.max())):
                # Probe just outside the edge midpoint (exterior is CCW: outside is right).
                dx, dz = x1 - x0, z1 - z0
                length = max((dx * dx + dz * dz) ** .5, 1e-9)
                ox, oz = dz / length * cell * 1.5, -dx / length * cell * 1.5
                n = label_at((x0 + x1) / 2 + ox, (z0 + z1) / 2 + oz)
                return n != 0 and n != k and tops[n] >= hmax - px * .5 and bases[n] <= base + px * .5

            out += prism(poly, base, height_of, cap_bottom=base > ground, wall_hidden=hidden)
    return np.asarray(out, dtype=np.float64)


def write_bin(path, tris):
    v = tris.reshape(-1, 3).astype('<f4')
    i = np.arange(len(v), dtype='<i4')
    with open(path, 'wb') as f:
        f.write(struct.pack('<ii', len(v), len(i)))
        f.write(v.tobytes())
        f.write(i.tobytes())


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('source')
    parser.add_argument('output')
    parser.add_argument('--cells', type=int, default=160)
    parser.add_argument('--levels', type=float, default=1.0, help='height quantization step, world units')
    parser.add_argument('--tolerance-px', type=float, default=1.0)
    parser.add_argument('--pixels', type=int, default=64)
    parser.add_argument('--roof-planes', action='store_true')
    parser.add_argument('--ground', action='store_true', help='extrude every region from the ground, ignoring the bottom map')
    args = parser.parse_args()
    tris = silhouette.load(args.source)
    out = build(tris, args.cells, args.levels, args.tolerance_px, args.pixels, args.roof_planes, use_bottom=not args.ground)
    write_bin(args.output, out)
    print(f"{Path(args.output).name}: {len(out)} triangles")


if __name__ == '__main__':
    main()
