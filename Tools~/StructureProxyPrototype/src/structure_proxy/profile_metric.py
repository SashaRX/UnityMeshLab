"""Exact periodic-profile correspondence and constrained knot removal.

The caller supplies an already established integer parameter annulus, provenance,
and protected knots. This module neither discovers rings nor certifies contacts.
Parameter height is a chain index, NOT a world coordinate: horizontal ledges are
therefore ordinary nondegenerate profile bands.

On every exact triangle-overlay cell both surfaces are affine. The squared norm
of their difference is convex, so its maximum is at an overlay vertex. The shared
complete annulus makes this a two-way whole-surface distance upper bound (not an
exact Hausdorff distance). Input floats are interpreted as their exact binary
rational values; no decimal rounding or tolerance silently enlarges the budget.
"""
from __future__ import annotations

from collections import Counter, defaultdict
from copy import deepcopy
from fractions import Fraction
import math

import numpy as np
from shapely import constrained_delaunay_triangles
from shapely.geometry import Polygon


def _q(value):
    if isinstance(value, np.generic):
        value = value.item()
    return Fraction(value)


def _points(values):
    return [tuple(_q(x) for x in p) for p in values]


def _integers(values, name, columns=None):
    array = np.asarray(values)
    if (array.dtype.kind not in 'iu' or array.dtype.kind == 'b'
            or (columns is not None and (array.ndim != 2 or array.shape[1] != columns))):
        raise ValueError(f'{name} must contain integer indices')
    return np.array(array, dtype=np.int64, copy=True)


def unwrap(points, angular_count, center=None):
    """Lift periodic integer coordinates into a deterministic shortest chart.

    An explicit center is used to lift a knot's star. Ambiguous wide stars are
    refused by removal_faces rather than guessing a different winding class.
    """
    n = int(angular_count)
    if n != angular_count or n < 3:
        raise ValueError('angular_count must be an integer of at least three')
    p = _integers(points, 'parameter coordinates', 2)
    if not len(p):
        return p
    if center is not None:
        p[:, 0] = int(center)+(p[:, 0]-int(center)+n//2) % n-n//2
        return p
    residues = p[:, 0] % n
    angles = sorted(set(map(int, residues)))
    gaps = [(angles[(i+1) % len(angles)]-a) % n for i, a in enumerate(angles)]
    if len(angles) == 1:
        p[:, 0] = residues
        return p
    choices = []
    for i, gap in enumerate(gaps):
        if gap != max(gaps):
            continue
        start = angles[(i+1) % len(angles)]
        lifted = residues.copy()
        lifted[lifted < start] += n
        # Preserve non-seam charts; put a seam chart immediately left of zero.
        if lifted.max() >= n:
            lifted -= n
        choices.append(lifted)
    p[:, 0] = min(choices, key=lambda a: (sum(a != residues), tuple(sorted(map(int, a)))))
    return p


def signed_area(points):
    """Twice the signed polygon area (exact when coordinates are rational)."""
    p = list(points)
    return sum(a[0]*b[1]-a[1]*b[0] for a, b in zip(p, p[1:]+p[:1]))


def orient(a, b, point):
    return (b[0]-a[0])*(point[1]-a[1])-(b[1]-a[1])*(point[0]-a[0])


def clip_exact(polygon, clip):
    """Intersect a convex polygon with a convex clip polygon using rationals."""
    out, boundary = _points(polygon), _points(clip)
    if signed_area(boundary) < 0:
        boundary.reverse()
    for a, b in zip(boundary, boundary[1:]+boundary[:1]):
        old, out = out, []
        for p, q in zip(old, old[1:]+old[:1]):
            dp, dq = orient(a, b, p), orient(a, b, q)
            if dp >= 0:
                out.append(p)
            if (dp < 0 < dq) or (dq < 0 < dp):
                t = dp/(dp-dq)
                out.append(tuple(p[k]+t*(q[k]-p[k]) for k in range(2)))
    return out


def evaluate_exact(point, uv, xyz):
    """Evaluate an affine triangle map without rounding floating coordinates."""
    point, uv, xyz = _points([point])[0], _points(uv), _points(xyz)
    denominator = orient(*uv)
    if not denominator:
        raise ValueError('Degenerate parameter triangle')
    b = orient(uv[0], point, uv[2])/denominator
    c = orient(uv[0], uv[1], point)/denominator
    a = 1-b-c
    return tuple(a*xyz[0][k]+b*xyz[1][k]+c*xyz[2][k] for k in range(3))


def _edges(faces):
    edges = defaultdict(list)
    for i, tri in enumerate(faces):
        for a, b in zip(tri, np.roll(tri, -1)):
            edges[tuple(sorted((int(a), int(b))))].append((i, int(a), int(b)))
    return edges


def _components(graph):
    remaining, sizes = set(graph), []
    while remaining:
        stack = [remaining.pop()]
        size = 0
        while stack:
            node = stack.pop()
            size += 1
            for neighbor in graph[node] & remaining:
                remaining.remove(neighbor)
                stack.append(neighbor)
        sizes.append(size)
    return sorted(sizes)


def topology(faces):
    """Indexed combinatorial topology; coordinates never establish adjacency."""
    faces = _integers(faces, 'faces', 3)
    edges, boundary, neighbors = _edges(faces), defaultdict(set), defaultdict(set)
    for i in range(len(faces)):
        neighbors[i]
    for (a, b), uses in edges.items():
        if len(uses) == 1:
            boundary[a].add(b)
            boundary[b].add(a)
        for i, _, _ in uses:
            neighbors[i].update(j for j, _, _ in uses if j != i)
    used = len(set(map(int, faces.flat)))
    return dict(vertices_used=used, triangles=len(faces), edges=len(edges),
                boundary_edges=sum(len(uses) == 1 for uses in edges.values()),
                boundary_loop_lengths=_components(boundary),
                boundary_degrees=sorted(set(map(len, boundary.values()))),
                nonmanifold_edges=sum(len(uses) > 2 for uses in edges.values()),
                winding_conflicts=sum(len(u) == 2 and u[0][1:] != u[1][1:][::-1]
                                      for u in edges.values()),
                euler=used-len(edges)+len(faces), components=len(_components(neighbors)))


def _normal(points):
    a = tuple(y-x for x, y in zip(points[0], points[1]))
    b = tuple(y-x for x, y in zip(points[0], points[2]))
    normal = (a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0])
    if not any(normal):
        raise ValueError('Geometrically degenerate profile triangle')
    return normal


def _dot(a, b):
    return sum(x*y for x, y in zip(a, b))


def _normal_angle(a, b):
    product = _dot(a, b)
    cosine = math.sqrt(float(product*product/(_dot(a, a)*_dot(b, b))))
    if product < 0:
        cosine = -cosine
    return math.degrees(math.acos(max(-1.0, min(1.0, cosine)))), product <= 0


def _mesh_arrays(mesh):
    vertices = np.asarray(mesh['vertices'], dtype=float)
    if vertices.ndim != 2 or vertices.shape[1] != 3 or not np.isfinite(vertices).all():
        raise ValueError('vertices must be finite (V,3) coordinates')
    uv = _integers(mesh['uv'], 'uv', 2)
    faces = _integers(mesh['faces'], 'faces', 3)
    n = mesh['angular_count']
    if isinstance(n, bool) or int(n) != n or n < 3:
        raise ValueError('angular_count must be an integer of at least three')
    if len(uv) != len(vertices) or not len(faces):
        raise ValueError('Profile coordinates and faces must be nonempty and aligned')
    if faces.min() < 0 or faces.max() >= len(vertices):
        raise ValueError('Face index outside vertices')
    if np.any(uv[:, 0] < 0) or np.any(uv[:, 0] >= n):
        raise ValueError('Angular lattice coordinates must lie in [0, angular_count)')
    return vertices, uv, faces, int(n)


def _require_annulus(faces):
    result = topology(faces)
    if (result['components'] != 1 or result['euler'] != 0
            or result['boundary_degrees'] != [2] or len(result['boundary_loop_lengths']) != 2
            or result['winding_conflicts'] or result['nonmanifold_edges']):
        raise ValueError('Profile must be a consistently wound open parameter annulus')
    # Edge manifoldness alone does not rule out pinched/nonmanifold vertices.
    stars = defaultdict(list)
    for face in faces:
        for vertex in face:
            stars[int(vertex)].append([int(x) for x in face if x != vertex])
    boundary = {v for edge, uses in _edges(faces).items() if len(uses) == 1 for v in edge}
    for vertex, opposite_edges in stars.items():
        link = defaultdict(set)
        for a, b in opposite_edges:
            link[a].add(b)
            link[b].add(a)
        degrees = sorted(map(len, link.values()))
        wanted = [1, 1]+[2]*(len(link)-2) if vertex in boundary else [2]*len(link)
        if len(_components(link)) != 1 or degrees != wanted:
            raise ValueError('Nonmanifold parameter vertex link')
    return result


def _prepare_reference(reference):
    vertices, uv, faces, n = _mesh_arrays(reference)
    source_ids = _integers(reference['source_face_ids'], 'source_face_ids')
    if source_ids.shape != (len(faces),) or len(set(map(int, source_ids))) != len(faces):
        raise ValueError('source_face_ids must uniquely identify every reference face')
    rows = sorted(set(map(int, uv[:, 1])))
    if len(rows) < 2 or rows != list(range(rows[0], rows[-1]+1)):
        raise ValueError('Profile chain indices must be consecutive integer rows')
    expected = {(i, j) for j in rows for i in range(n)}
    if set(map(tuple, uv)) != expected or len(uv) != len(expected):
        raise ValueError('Reference must have exactly one knot per angular/chain lattice position')
    top = _require_annulus(faces)
    lifted, cells, signs = [], defaultdict(list), set()
    for face in faces:
        p = unwrap(uv[face], n)
        if tuple(np.ptp(p, axis=0)) != (1, 1):
            raise ValueError('Reference face must occupy one unit parameter cell')
        polygon = _points(p)
        area = signed_area(polygon)
        if abs(area) != 1:
            raise ValueError('Degenerate reference parameter triangle')
        signs.add(1 if area > 0 else -1)
        lifted.append(polygon)
        cells[(int(p[:, 0].min()) % n, int(p[:, 1].min()))].append(polygon)
    if len(signs) != 1 or set(cells) != {(i, j) for i in range(n) for j in rows[:-1]}:
        raise ValueError('Reference triangles do not cover the parameter annulus')
    for triangles in cells.values():
        if len(triangles) != 2 or signed_area(clip_exact(*triangles)) != 0:
            raise ValueError('Reference parameter cell has overlap or missing coverage')
    exact_vertices = _points(vertices)
    xyz = [[exact_vertices[int(i)] for i in face] for face in faces]
    normals = [_normal(triangle) for triangle in xyz]
    return dict(vertices=vertices, uv=uv, faces=faces, n=n, source_ids=source_ids,
                lifted=lifted, xyz=xyz, normals=normals, topology=top,
                lower=np.array([[min(p[k] for p in t) for k in range(2)] for t in lifted], int),
                upper=np.array([[max(p[k] for p in t) for k in range(2)] for t in lifted], int))


def _overlay(prepared, mesh, local_faces=None, full=False):
    vertices, uv, faces, n = _mesh_arrays(mesh)
    if n != prepared['n']:
        raise ValueError('Candidate and reference periods differ')
    if local_faces is not None:
        faces = _integers(local_faces, 'local_faces', 3)
    if full:
        candidate_topology = _require_annulus(faces)
        for key in ('boundary_loop_lengths', 'euler', 'components'):
            if candidate_topology[key] != prepared['topology'][key]:
                raise ValueError('Candidate changed open annulus topology')
    exact_vertices = _points(vertices)
    maximum, angle, flips, count, covered = Fraction(0), 0.0, 0, 0, Fraction(0)
    provenance, reference_areas, patches = [], [Fraction(0)]*len(prepared['faces']), []
    for face in faces:
        if min(face) < 0 or max(face) >= len(vertices):
            raise ValueError('Local face index outside vertices')
        lifted = unwrap(uv[face], n)
        parameter_area = abs(signed_area(_points(lifted)))
        if not parameter_area:
            raise ValueError('Degenerate candidate parameter triangle')
        xyz = [exact_vertices[int(i)] for i in face]
        normal = _normal(xyz)
        area, hits, local_patches = Fraction(0), set(), []
        for shift in (-n, 0, n):
            shifted = lifted.copy()
            shifted[:, 0] += shift
            low, high = shifted.min(0), shifted.max(0)
            possible = np.flatnonzero(np.all(prepared['upper'] >= low, axis=1)
                                      & np.all(prepared['lower'] <= high, axis=1))
            polygon = _points(shifted)
            for i in possible:
                overlap = clip_exact(polygon, prepared['lifted'][i])
                overlap_area = abs(signed_area(overlap))
                if not overlap_area:
                    continue
                count += 1
                area += overlap_area
                reference_areas[i] += overlap_area
                hits.add(int(prepared['source_ids'][i]))
                departure, flipped = _normal_angle(normal, prepared['normals'][i])
                angle, flips = max(angle, departure), flips+int(flipped)
                for point in overlap:
                    a = evaluate_exact(point, polygon, xyz)
                    b = evaluate_exact(point, prepared['lifted'][i], prepared['xyz'][i])
                    maximum = max(maximum, sum((x-y)**2 for x, y in zip(a, b)))
                if full:
                    local_patches.append((int(i), overlap))
        if area != parameter_area:
            raise ValueError('Parameter overlay does not tile candidate face')
        patches.append(local_patches)
        covered += area
        provenance.append(sorted(hits))
    if full:
        # Check every source triangle's area AND pairwise interior multiplicity;
        # equal total areas alone could conceal an overlap balanced by a hole.
        by_source = defaultdict(list)
        for face_patches in patches:
            for source, polygon in face_patches:
                by_source[source].append(polygon)
        for i, source in enumerate(prepared['lifted']):
            if reference_areas[i] != abs(signed_area(source)):
                raise ValueError('Candidate does not cover the complete parameter annulus')
            polygons = by_source[i]
            for j, a in enumerate(polygons):
                for b in polygons[j+1:]:
                    if signed_area(clip_exact(a, b)):
                        raise ValueError('Candidate parameter triangles overlap')
    return dict(maximum_m=math.sqrt(float(maximum)), maximum_squared_exact=maximum,
                maximum_normal_degrees=angle, flipped_patch_count=flips,
                overlay_cells=count, parameter_double_area=int(covered), face_sources=provenance)


def surface_bound(reference, mesh, local_faces=None):
    """Return exact squared correspondence bound and geometric normal/provenance audit.

    With local_faces, only those patches are certified; otherwise both complete
    parameter covers and the open topology are validated. Fractions in the report
    intentionally remain exact and require an explicit caller JSON encoding.
    """
    return _overlay(_prepare_reference(reference), mesh, local_faces, full=local_faces is None)


def removal_faces(mesh, knot, *, triangulation='whole_star'):
    """Propose a winding-preserving interior star retriangulation, or return None."""
    if triangulation not in ('whole_star', 'profile_chord'):
        raise ValueError('Unknown profile triangulation strategy')
    faces, uv, n = np.asarray(mesh['faces']), np.asarray(mesh['uv']), mesh['angular_count']
    incident = np.flatnonzero(np.any(faces == knot, axis=1))
    if len(incident) < 3:
        return None
    boundary = []
    for tri in faces[incident]:
        boundary.extend((int(a), int(b)) for a, b in zip(tri, np.roll(tri, -1))
                        if a != knot and b != knot)
    successor = dict(boundary)
    if len(successor) != len(boundary) or len(set(successor.values())) != len(boundary):
        return None
    start = (boundary[0][0] if triangulation == 'whole_star' else
             min(successor, key=lambda v: tuple(map(int, uv[v][::-1]))))
    order = [start]
    while successor.get(order[-1]) != start:
        following = successor.get(order[-1])
        if following is None or following in order:
            return None
        order.append(following)
    if len(order) != len(boundary):
        return None
    lifted = unwrap(uv[order], n, center=int(uv[knot, 0]))
    polygon = Polygon(lifted)
    if not polygon.is_valid or polygon.area <= 0 or np.ptp(lifted[:, 0]) >= n:
        return None
    points = _points(lifted)
    sign = 1 if signed_area(points) > 0 else -1
    lookup = {tuple(map(int, p)): int(v) for p, v in zip(lifted, order)}
    if len(lookup) != len(order):
        return None
    # Preserve the explicit angular profile chain when both adjacent surviving
    # knots exist. Unconstrained cocircular CDT ties can otherwise bridge across
    # an angular corner rather than simplify the longitudinal profile.
    column = int(uv[knot, 0])
    below = [i for i, p in enumerate(lifted) if p[0] == column and p[1] < uv[knot, 1]]
    above = [i for i, p in enumerate(lifted) if p[0] == column and p[1] > uv[knot, 1]]
    parts = [points]
    if triangulation == 'profile_chord' and below and above:
        a = max(below, key=lambda i: lifted[i, 1])
        b = min(above, key=lambda i: lifted[i, 1])
        a, b = sorted((a, b))
        parts = [points[a:b+1], points[b:]+points[:a+1]]
        if (any(not Polygon(part).is_valid or Polygon(part).area <= 0 for part in parts)
                or sum(abs(signed_area(part)) for part in parts) != abs(signed_area(points))):
            return None
    new, area = [], Fraction(0)
    for part in parts:
        # Canonical input and output remove source-face and vertex-ID tie effects.
        canonical = part
        if triangulation == 'profile_chord':
            canonical = part if signed_area(part) > 0 else list(reversed(part))
            first = min(range(len(canonical)), key=lambda i: canonical[i])
            canonical = canonical[first:]+canonical[:first]
        for triangle in constrained_delaunay_triangles(Polygon(canonical)).geoms:
            raw = list(triangle.exterior.coords)[:-1]
            if any(tuple(p) not in lookup for p in raw):
                return None
            pp = [tuple(map(int, p)) for p in raw]
            if signed_area(pp)*sign < 0:
                pp.reverse()
            face = [lookup[p] for p in pp]
            # The default face chart must match the star chart up to one period.
            chart = unwrap(uv[face], n)
            differences = np.asarray(pp)-chart
            if np.any(differences[:, 1]) or len(set(map(int, differences[:, 0]))) != 1:
                return None
            if triangulation == 'profile_chord':
                first = min(range(3), key=lambda i: tuple(map(int, uv[face[i]][::-1])))
                face = face[first:]+face[:first]
            new.append(face)
            area += abs(signed_area(pp))
    if len(new) != len(incident)-2 or area != abs(signed_area(points)):
        return None
    if triangulation == 'profile_chord':
        new.sort(key=lambda face: tuple(tuple(map(int, uv[v][::-1])) for v in face))
    return incident, np.array(new, dtype=np.int64)


def simplify_profile(reference, budget, protected_knots, normal_limit=75.0, *,
                     triangulation='whole_star'):
    """Remove eligible interior knots within the original-surface metric budget.

    Every open-boundary knot must be explicitly protected by the caller. Contact
    and attribute constraints are caller responsibilities. Vertex arrays remain
    source-identical, including unused knots; only faces and face_sources change.
    Metric ranking ties use chain/angular coordinates, never source IDs or world
    axes. The default whole_star policy preserves prototype CDT vertex/face order
    for replay parity; its cocircular ties can depend on source face ordering and
    GEOS version. Opt-in profile_chord preserves available angular chain chords
    and canonicalizes triangulator order. Reparameterizing a symmetric annulus
    can change ties; arbitrary floating transforms also change exact input bits.
    """
    try:
        exact_budget = _q(budget)
    except (TypeError, ValueError, OverflowError) as exc:
        raise ValueError('Approximation budget must be finite and nonnegative') from exc
    if exact_budget < 0:
        raise ValueError('Approximation budget must be finite and nonnegative')
    if not math.isfinite(float(normal_limit)) or not 0 <= normal_limit <= 180:
        raise ValueError('normal_limit must be finite and between zero and 180 degrees')
    if triangulation not in ('whole_star', 'profile_chord'):
        raise ValueError('Unknown profile triangulation strategy')
    prepared = _prepare_reference(reference)
    protected = set()
    for knot in protected_knots:
        if isinstance(knot, bool) or int(knot) != knot or not 0 <= knot < len(prepared['vertices']):
            raise ValueError('Protected knot must identify an existing integer vertex')
        protected.add(int(knot))
    boundary = {v for edge, uses in _edges(prepared['faces']).items() if len(uses) == 1 for v in edge}
    if not boundary <= protected:
        raise ValueError('Caller must explicitly protect every open-end boundary knot')
    mesh = deepcopy(dict(reference))
    mesh['vertices'], mesh['uv'], mesh['faces'] = (prepared['vertices'].copy(), prepared['uv'].copy(),
                                                prepared['faces'].copy())
    history, rejected, first_removals = [], Counter(), []
    exact_limit = exact_budget*exact_budget
    while True:
        candidates = []
        eligible = set(map(int, mesh['faces'].flat))-protected
        for knot in sorted(eligible, key=lambda v: tuple(map(int, mesh['uv'][v][::-1]))):
            proposal = removal_faces(mesh, knot, triangulation=triangulation)
            if proposal is None:
                rejected['invalid_parameter_star'] += 1
                continue
            incident, replacement = proposal
            try:
                bound = _overlay(prepared, mesh, replacement)
            except ValueError:
                rejected['invalid_surface_patch'] += 1
                continue
            record = dict(knot=knot, ring=int(reference['ring_ids'][knot]) if 'ring_ids' in reference else
                          int(mesh['uv'][knot, 1]), angle=int(mesh['uv'][knot, 0]),
                          bound_m=bound['maximum_m'], normal_degrees=bound['maximum_normal_degrees'])
            if not history:
                first_removals.append(record)
            if (bound['maximum_squared_exact'] > exact_limit or bound['flipped_patch_count']
                    or bound['maximum_normal_degrees'] > normal_limit):
                rejected['metric_bounds'] += 1
                continue
            ranking = (bound['maximum_squared_exact'], bound['maximum_normal_degrees'],
                       tuple(map(int, mesh['uv'][knot][::-1])))
            candidates.append((ranking, knot, incident, replacement, bound, record))
        if not candidates:
            break
        _, knot, incident, replacement, bound, record = min(candidates, key=lambda c: c[0])
        keep = np.ones(len(mesh['faces']), bool)
        keep[incident] = False
        proposed_faces = np.vstack((mesh['faces'][keep], replacement))
        top = _require_annulus(proposed_faces)
        if top['boundary_loop_lengths'] != prepared['topology']['boundary_loop_lengths']:
            raise ValueError('Removal changed an open boundary')
        mesh['faces'] = proposed_faces
        history.append(dict(knot=knot, ring=record['ring'], angle=record['angle'],
                            surface_bound_m=bound['maximum_m'],
                            maximum_squared_exact=bound['maximum_squared_exact'],
                            normal_degrees=bound['maximum_normal_degrees'], triangles_removed=2))
    final = _overlay(prepared, mesh, full=True)
    if (final['maximum_squared_exact'] > exact_limit or final['flipped_patch_count']
            or final['maximum_normal_degrees'] > normal_limit):
        raise ValueError('Final surface certificate exceeds the requested metric limits')
    mesh['face_sources'] = final.pop('face_sources')
    return mesh, dict(budget_m=float(exact_budget), budget_squared_exact=exact_limit,
                      normal_limit_degrees=float(normal_limit), protected_knots=len(protected),
                      accepted_removals=len(history), triangles=len(mesh['faces']), history=history,
                      rejection_counts=dict(rejected), first_removal_ranked=sorted(first_removals,
                      key=lambda r: (r['bound_m'], r['normal_degrees'], r['angle'])), surface=final,
                      topology=topology(mesh['faces']), triangulation_strategy=triangulation,
                      tie_breaking='Exact squared bound, geometric normal angle, then supplied chain/angular coordinates; independent of source IDs, vertex IDs and world axes. whole_star preserves prototype face-order/CDT tie sensitivity. profile_chord canonicalizes face order. Symmetric ties can change under parameter gauge changes, GEOS versions or floating transform roundoff.',
                      proof_scope='Complete periodic parameter correspondence; no self-intersection, contact, attribute-transfer or bake certification.')
