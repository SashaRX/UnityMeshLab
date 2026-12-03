"""Extract a restricted periodic profile from explicit original source triangles.

This proposes NEW receiver knots at exactly equal source positions. It never
welds or rewrites MeshData, and is not canonical source topology, a seam-preserving
simplifier, automatic component discovery, or a bake/attribute certificate.

Admission requires an explicit axial direction, small declared analysis-level
bins, convex equal-sized rings, one monotone unbranched ring path, uniquely
nearest radial band correspondence and complete oriented two-triangle cells.
Same-level annular ledges are separated using their literal patch boundaries.
No model, owner, source face number, or legacy role is a geometry selector.
"""
from __future__ import annotations

from collections import Counter, defaultdict
import math
import numpy as np

from .model import MeshData


def _fail(message):
    raise ValueError('Profile chain: ' + message)


def _unit(value, name):
    v = np.asarray(value, dtype=float)
    if v.shape != (3,) or not np.isfinite(v).all():
        _fail(name + ' must be a finite three-vector')
    length = float(np.linalg.norm(v))
    if not math.isfinite(length) or length <= 0:
        _fail(name + ' must be nonzero')
    return v / length


def _edge_uses(faces):
    result = defaultdict(list)
    for face, triangle in enumerate(faces):
        for corner in range(3):
            a, b = map(int, (triangle[corner], triangle[(corner + 1) % 3]))
            result[tuple(sorted((a, b)))].append((face, corner, a, b))
    return result


def _components(graph):
    remaining = set(graph)
    parts = []
    while remaining:
        start = remaining.pop()
        stack, part = [start], {start}
        while stack:
            current = stack.pop()
            found = graph[current] & remaining
            remaining.difference_update(found)
            part.update(found)
            stack.extend(found)
        parts.append(part)
    return parts


def _closed_cycles(graph, description):
    if not graph or any(len(neighbors) != 2 for neighbors in graph.values()):
        _fail(description + ' is broken or branched')
    parts = _components(graph)
    if any(len(part) < 3 for part in parts):
        _fail(description + ' contains a collapsed ring')
    return parts


def _literal_receiver(source, rows):
    """Exact-coordinate hypothesis with exhaustive face/corner provenance."""
    positions, raw_ids, corners, lookup, faces = [], [], [], {}, []
    for row in rows:
        face = []
        for corner, raw in enumerate(source.faces[row]):
            raw = int(raw)
            # Relative positions, not rounded world coordinates, establish the
            # hypothesis. Distinct coordinates can never merge via a tolerance.
            point = tuple(source.vertices[raw])
            knot = lookup.get(point)
            if knot is None:
                knot = len(positions)
                lookup[point] = knot
                positions.append(source.vertices[raw] + source.origin)
                raw_ids.append(set())
                corners.append([])
            raw_ids[knot].add(raw)
            corners[knot].append((int(row), corner, raw))
            face.append(knot)
        faces.append(face)
    vertices, faces = np.asarray(positions), np.asarray(faces, dtype=np.int64)
    if len({tuple(p) for p in vertices}) != len(vertices):
        _fail('world-coordinate precision collapses distinct source positions')
    if any(len(set(face)) != 3 for face in faces):
        _fail('source has a geometrically collapsed triangle')
    if len({tuple(sorted(face)) for face in faces}) != len(faces):
        _fail('duplicate coincident source sheet/multiplicity is ambiguous')
    cross = np.cross(vertices[faces[:, 1]] - vertices[faces[:, 0]],
                     vertices[faces[:, 2]] - vertices[faces[:, 0]])
    if not np.isfinite(cross).all() or np.any(np.linalg.norm(cross, axis=1) == 0):
        _fail('source contains a degenerate triangle')
    if not np.array_equal(vertices[faces], source.triangles[rows]):
        _fail('literal source face/corner bijection failed')
    return vertices, faces, raw_ids, corners


def _incidence(faces, vertex_count):
    """Check every finite edge, winding, face component and vertex fan."""
    edges = _edge_uses(faces)
    boundary, face_graph = defaultdict(set), {i: set() for i in range(len(faces))}
    for (a, b), uses in edges.items():
        if len(uses) > 2:
            _fail('nonmanifold finite edge or overlapping sheet multiplicity')
        if len(uses) == 2:
            left, right = uses
            if left[2:] != right[2:][::-1]:
                _fail('reciprocal finite source edge winding conflicts')
            face_graph[left[0]].add(right[0])
            face_graph[right[0]].add(left[0])
        else:
            boundary[a].add(b)
            boundary[b].add(a)
    if len(_components(face_graph)) != 1:
        _fail('selected source is disconnected or contains ambiguous sheets')
    ends = _closed_cycles(boundary, 'open source boundary')
    if len(ends) != 2:
        _fail('exactly two true open source ends are required; no caps')
    links = [defaultdict(set) for _ in range(vertex_count)]
    for triangle in faces:
        for i in range(3):
            v, a, b = map(int, (triangle[i], triangle[(i+1) % 3], triangle[(i+2) % 3]))
            links[v][a].add(b)
            links[v][b].add(a)
    for v, link in enumerate(links):
        degrees = Counter(map(len, link.values()))
        wanted = degrees.get(1, 0) == 2 if v in boundary else degrees.get(1, 0) == 0
        if not wanted or any(d not in (1, 2) for d in degrees) or len(_components(link)) != 1:
            _fail('ambiguous or pinched source vertex fan')
    if vertex_count - len(edges) + len(faces) != 0:
        _fail('receiver incidence is not an open annulus')
    return edges, ends


def _axial_levels(vertices, axis, tolerance):
    # Centering reduces cancellation and translates with the input geometry.
    height = (vertices - vertices.mean(axis=0)) @ axis
    order = np.argsort(height, kind='stable')
    groups, current = [], []
    for vertex in order:
        vertex = int(vertex)
        if current and height[vertex] - height[current[-1]] > tolerance:
            groups.append(current)
            current = []
        current.append(vertex)
    groups.append(current)
    spread = [float(np.ptp(height[group])) for group in groups]
    # Reject tolerance chaining rather than selecting an ID-dependent partition.
    if max(spread) > tolerance:
        _fail('ambiguous axial tolerance clustering; reduce the level tolerance')
    levels = np.empty(len(vertices), dtype=np.int64)
    for level, group in enumerate(groups):
        levels[group] = level
    return levels, height, groups, spread


def _source_rings(faces, edges, levels):
    level_graph = defaultdict(set)
    flat = np.all(levels[faces] == levels[faces[:, :1]], axis=1)
    for (a, b), uses in edges.items():
        if levels[a] != levels[b]:
            continue
        # Internal diagonals/radial edges of a same-level annular patch are
        # discarded for analysis, not removed from source or receiver triangles.
        if sum(bool(flat[use[0]]) for use in uses) == 2:
            continue
        level_graph[a].add(b)
        level_graph[b].add(a)
    if set(level_graph) != set(range(len(levels))):
        _fail('source vertices are not covered by closed axial ring boundaries')
    rings = _closed_cycles(level_graph, 'source level ring')
    membership = np.empty(len(levels), dtype=np.int64)
    for ring, vertices in enumerate(rings):
        membership[list(vertices)] = ring
        if len(set(levels[list(vertices)])) != 1:
            _fail('ring crosses declared axial levels')
    graph = {i: set() for i in range(len(rings))}
    bands = defaultdict(list)
    for row, face in enumerate(faces):
        owners = tuple(sorted(set(map(int, membership[face]))))
        if len(owners) != 2:
            _fail('source triangle does not connect exactly two rings')
        a, b = owners
        graph[a].add(b)
        graph[b].add(a)
        bands[owners].append(row)
    ends = [ring for ring, neighbors in graph.items() if len(neighbors) == 1]
    if len(ends) != 2 or any(len(neighbors) not in (1, 2) for neighbors in graph.values()) or len(_components(graph)) != 1:
        _fail('ring adjacency is disconnected, cyclic or branched')
    return rings, membership, graph, bands, ends, level_graph


def _chain(rings, graph, ends, levels, height):
    means = [float(np.mean(height[list(rings[ring])])) for ring in ends]
    if levels[next(iter(rings[ends[0]]))] == levels[next(iter(rings[ends[1]]))]:
        _fail('ambiguous axial start: both open ends occupy the same level')
    first = ends[int(np.argmin(means))]
    chain = [first]
    previous = None
    while True:
        following = graph[chain[-1]] - ({previous} if previous is not None else set())
        if not following:
            break
        if len(following) != 1:
            _fail('branched ring traversal')
        previous = chain[-1]
        chain.append(next(iter(following)))
        if len(chain) > len(rings):
            _fail('cyclic ring traversal')
    if len(chain) != len(rings):
        _fail('ring path does not cover all selected source faces')
    ring_levels = [int(levels[next(iter(rings[ring]))]) for ring in chain]
    if any(b-a not in (0, 1) for a, b in zip(ring_levels, ring_levels[1:])):
        _fail('ring chain retraces or skips axial levels')
    return chain, ring_levels


def _radial_frame(vertices, first, axis, radial_hint, tolerance):
    points = vertices[list(first)]
    center = points.mean(axis=0)
    radial = points-center
    radial -= (radial@axis)[:, None]*axis
    if radial_hint is None:
        lengths = np.linalg.norm(radial, axis=1)
        winners = np.flatnonzero(lengths.max()-lengths <= tolerance)
        if len(winners) != 1:
            _fail('ambiguous radial gauge; supply an explicit radial_hint')
        first_axis = radial[int(winners[0])]
        kind = 'unique-farthest-source-radial-vector'
    else:
        first_axis = _unit(radial_hint, 'radial_hint')
        first_axis = first_axis - np.dot(first_axis, axis)*axis
        if np.linalg.norm(first_axis) <= 1e-12:
            _fail('radial_hint must not be parallel to axis')
        kind = 'explicit-radial-hint'
    first_axis = _unit(first_axis, 'radial frame')
    return np.column_stack((first_axis, np.cross(axis, first_axis))), kind


def _ordered_ring(vertices, ring, basis, source_edges, tolerance):
    points = vertices[list(ring)]
    center = points.mean(axis=0)
    projected = (points-center)@basis
    radii = np.linalg.norm(projected, axis=1)
    if np.min(radii) <= tolerance:
        _fail('collapsed radial ring')
    order = np.argsort(np.arctan2(projected[:, 1], projected[:, 0]), kind='stable')
    ids = np.asarray(list(ring), dtype=np.int64)[order]
    polygon = projected[order]
    actual_edges = {tuple(sorted((int(a), int(b)))) for a, b in zip(ids, np.roll(ids, -1))}
    expected_edges = {tuple(sorted((a, b))) for a in ring for b in source_edges[a]}
    if actual_edges != expected_edges:
        _fail('ring is not simple in its source cyclic order')
    # Strict half-plane convexity also excludes collinear/duplicated corners.
    scale = float(np.max(radii))
    for a, b in zip(polygon, np.roll(polygon, -1, axis=0)):
        delta = b-a
        side = delta[0]*(polygon[:, 1]-a[1])-delta[1]*(polygon[:, 0]-a[0])
        if np.any(side < -tolerance*scale) or np.count_nonzero(side > tolerance*scale) != len(polygon)-2:
            _fail('ring must be strictly convex and simple')
    directions = polygon/np.linalg.norm(polygon, axis=1)[:, None]
    return ids, directions


def _cell_proof(faces, lower, upper):
    n = len(lower)
    lower_index, upper_index = {int(v): i for i, v in enumerate(lower)}, {int(v): i for i, v in enumerate(upper)}
    cells = defaultdict(list)
    signs = set()
    for row, face in faces:
        low = [lower_index[int(v)] for v in face if int(v) in lower_index]
        high = [upper_index[int(v)] for v in face if int(v) in upper_index]
        pair = low if len(low) == 2 else high
        if len(pair) != 2 or len(low)+len(high) != 3:
            _fail('invalid cross-band corner incidence')
        a, b = pair
        if (b-a) % n == 1:
            cell = a
        elif (a-b) % n == 1:
            cell = b
        else:
            _fail('cross-band triangle skips an angular ring edge')
        if any(i not in (cell, (cell+1) % n) for i in low+high):
            _fail('cross-band source correspondence does not cover periodic cells')
        coordinates = []
        for v in face:
            j, i = (0, lower_index[int(v)]) if int(v) in lower_index else (1, upper_index[int(v)])
            coordinates.append((0 if i == cell else 1, j))
        p, q, r = np.asarray(coordinates)
        determinant = int((q[0]-p[0])*(r[1]-p[1])-(q[1]-p[1])*(r[0]-p[0]))
        if abs(determinant) != 1:
            _fail('parameter triangle is degenerate or over-covers a cell')
        signs.add(determinant)
        cells[cell].append((row, set(map(int, face))))
    if set(cells) != set(range(n)) or len(signs) != 1:
        _fail('periodic source cells are incomplete or winding-inconsistent')
    for cell, uses in cells.items():
        expected = {int(lower[cell]), int(lower[(cell+1) % n]), int(upper[cell]), int(upper[(cell+1) % n])}
        if len(uses) != 2 or uses[0][1] | uses[1][1] != expected or len(uses[0][1] & uses[1][1]) != 2:
            _fail('each finite parameter cell must contain exactly two source triangles')
        diagonal = uses[0][1] & uses[1][1]
        if len(diagonal & set(lower_index)) != 1 or len(diagonal & set(upper_index)) != 1:
            _fail('cell triangles do not share one reciprocal diagonal')
    return cells, next(iter(signs))


def extract_profile_chain(source: MeshData, face_ids, *, axis, radial_hint=None,
                          level_tolerance=1e-7, geometry_tolerance=1e-10):
    """Return source-exact receiver arrays plus a fully scoped extraction report.

    ``face_ids`` are explicit local MeshData face rows, not owner/role selectors.
    Selected faces require unique singleton original lineage. ``vertices`` are
    world-space, ``source_face_rows`` align with output faces, ``vertex_raw_ids``
    refer to unchanged local source vertex indices, and ``uv`` is an integer
    periodic parameter gauge. Axis and any radial hint must rotate with geometry.

    Tolerances classify only axial levels and geometric ambiguity. No source or
    output coordinate is quantized or moved. Missing/ambiguous geometry raises
    ValueError; there is no RAW fallback or silent role-graph interpretation.
    Full exact self-intersection checks gate admission. A separate full-source
    external-contact audit remains required before using this receiver.
    """
    if not isinstance(source, MeshData):
        _fail('source must be MeshData')
    raw_rows = np.asarray(face_ids)
    if raw_rows.ndim != 1 or not len(raw_rows) or not np.issubdtype(raw_rows.dtype, np.integer):
        _fail('face_ids must be a nonempty integer vector')
    if len(set(map(int, raw_rows))) != len(raw_rows) or np.any(raw_rows < 0) or np.any(raw_rows >= len(source.faces)):
        _fail('face_ids must be unique valid local source rows')
    rows = np.sort(raw_rows.astype(np.int64))
    if any(len(source.lineage[int(i)]) != 1 for i in rows):
        _fail('source requires unambiguous singleton original face lineage')
    source_ids = np.asarray([source.lineage[int(i)][0] for i in rows], dtype=np.int64)
    if len(set(source_ids.tolist())) != len(source_ids):
        _fail('original source face identities must be unique')
    for name, tolerance in (('level_tolerance', level_tolerance), ('geometry_tolerance', geometry_tolerance)):
        if not np.isscalar(tolerance) or not math.isfinite(tolerance) or tolerance <= 0:
            _fail(name + ' must be finite and positive')
    up = _unit(axis, 'axis')
    digest = source.digest()
    vertices, faces, raw_ids, corners = _literal_receiver(source, rows)
    edges, open_ends = _incidence(faces, len(vertices))
    levels, height, level_groups, spread = _axial_levels(vertices, up, level_tolerance)
    rings, membership, graph, bands, ends, ring_edges = _source_rings(faces, edges, levels)
    sizes = {len(ring) for ring in rings}
    if len(sizes) != 1:
        _fail('all rings must have the same angular corner count')
    n = next(iter(sizes))
    if len(rings) < 2:
        _fail('at least two source rings are required')
    chain, ring_levels = _chain(rings, graph, ends, levels, height)
    if {frozenset(x) for x in open_ends} != {frozenset(rings[chain[0]]), frozenset(rings[chain[-1]])}:
        _fail('ring chain ends differ from the two true source boundaries')
    basis, gauge_kind = _radial_frame(vertices, rings[chain[0]], up, radial_hint, geometry_tolerance)
    ordered, directions = [], []
    for ring in chain:
        ids, radial = _ordered_ring(vertices, rings[ring], basis, ring_edges, geometry_tolerance)
        ordered.append(ids)
        directions.append(radial)
    first_scores = directions[0][:, 0]
    winners = np.flatnonzero(first_scores.max()-first_scores <= geometry_tolerance)
    if len(winners) != 1:
        _fail('ambiguous first-ring radial gauge; choose another radial_hint')
    offset = int(winners[0])
    ordered[0] = np.roll(ordered[0], -offset)
    directions[0] = np.roll(directions[0], -offset, axis=0)
    band_report, signs = [], set()
    for j in range(1, len(chain)):
        scores = np.asarray([np.sum((directions[j-1]-np.roll(directions[j], -k, axis=0))**2) for k in range(n)])
        candidates = np.flatnonzero(scores-scores.min() <= geometry_tolerance)
        if len(candidates) != 1:
            _fail('ambiguous nearest radial cross-band correspondence')
        shift = int(candidates[0])
        ordered[j] = np.roll(ordered[j], -shift)
        directions[j] = np.roll(directions[j], -shift, axis=0)
        band_rows = bands[tuple(sorted((chain[j-1], chain[j])))]
        cells, sign = _cell_proof([(row, faces[row]) for row in band_rows], ordered[j-1], ordered[j])
        signs.add(sign)
        band_report.append(dict(rings=[j-1, j], same_axial_level=ring_levels[j-1] == ring_levels[j],
                                radial_score=float(scores[shift]), radial_runner_up_score=float(np.sort(scores)[1]),
                                source_face_rows=[int(rows[i]) for i in band_rows],
                                source_face_ids=[int(source_ids[i]) for i in band_rows],
                                cells=[dict(angular_index=i, source_face_rows=[int(rows[t[0]]) for t in cells[i]]) for i in range(n)]))
    if len(signs) != 1:
        _fail('source bands reverse the parameter orientation')
    ordering = np.concatenate(ordered)
    remap = np.empty(len(vertices), dtype=np.int64)
    remap[ordering] = np.arange(len(ordering))
    output_vertices, output_faces = vertices[ordering].copy(), remap[faces]
    uv = np.asarray([(angle, ring) for ring in range(len(chain)) for angle in range(n)], dtype=np.int64)
    output_raw = [sorted(raw_ids[int(i)]) for i in ordering]
    output_corners = [[dict(source_face_row=row, source_corner=corner, source_vertex_id=raw)
                       for row, corner, raw in corners[int(i)]] for i in ordering]
    if not np.array_equal(output_vertices[output_faces], source.triangles[rows]) or source.digest() != digest:
        _fail('immutable source or literal oriented corner proof changed')
    finite_edges = []
    for edge, uses in _edge_uses(output_faces).items():
        finite_edges.append(dict(knots=list(edge), boundary=len(uses) == 1,
                                 uses=[dict(source_face_row=int(rows[f]), source_face_id=int(source_ids[f]),
                                            source_corner=c, directed_knots=[a, b],
                                            raw_edge=[int(source.faces[rows[f], c]), int(source.faces[rows[f], (c+1) % 3])])
                                       for f, c, a, b in uses]))
    from .profile_contacts import audit_profile_self_intersections
    self_audit = audit_profile_self_intersections(dict(vertices=output_vertices, faces=output_faces))
    if not self_audit['passed']:
        _fail('exact finite self-intersection audit rejected the receiver hypothesis: ' +
              str(self_audit['unallowed_count']) + ' unallowed triangle pairs')
    report = dict(schema='structure-proxy.source-profile-chain.v1', status='extracted-pending-external-contact-audit',
                  source_content_sha256=digest, source_face_rows=rows.tolist(), source_face_ids=source_ids.tolist(),
                  receiver_mode='new-geometry-for-bake-hypothesis', axis=up.tolist(), radial_frame=basis.tolist(),
                  radial_gauge=gauge_kind, radial_hint=None if radial_hint is None else np.asarray(radial_hint, dtype=float).tolist(),
                  level_tolerance=float(level_tolerance), geometry_tolerance=float(geometry_tolerance),
                  maximum_level_spread=max(spread), ring_count=len(chain), angular_count=n,
                  axial_level_count=len(level_groups), ring_axial_levels=ring_levels,
                  same_level_band_count=sum(b['same_axial_level'] for b in band_report), bands=band_report,
                  source_face_count=len(rows), receiver_face_count=len(output_faces),
                  source_corner_count=3*len(rows), receiver_knots=len(output_vertices),
                  raw_source_vertex_count=len(set(source.faces[rows].ravel().tolist())),
                  boundary_loop_lengths=sorted(map(len, open_ends)),
                  boundary_knots=[list(range(n)), list(range((len(chain)-1)*n, len(chain)*n))],
                  euler_characteristic=0, connected_components=1, duplicate_oriented_or_reversed_faces=0,
                  nonmanifold_edges=0, winding_conflicts=0, vertex_fans_verified=True,
                  literal_source_corner_proof=True, reciprocal_face_bijection=True,
                  finite_incidence_verified=True, finite_edge_incidence=finite_edges,
                  source_corner_provenance=output_corners, complete_two_triangle_parameter_cells=True,
                  parameter_orientation=next(iter(signs)), source_multiplicity_retained=True,
                  canonical_source_topology=False, source_indices_changed=False, source_coordinates_moved=False,
                  source_channels_transferred=False, source_channels_preserved_in_immutable_input=True,
                  seam_preserving_simplification=False, full_self_intersection_audit=True, self_intersection_audit=self_audit,
                  external_contact_audit=False, bake_validated=False,
                  limitations=['Explicit source component and axial frame are required.',
                               'Restricted monotone convex equal-sized rings; no automatic whole-building claim.',
                               'Full-source external-contact audit remains mandatory.',
                               'New receiver connectivity does not establish canonical source seams or attribute transfer.'])
    return dict(vertices=output_vertices, faces=output_faces, uv=uv, angular_count=n,
                source_face_ids=source_ids, source_face_rows=rows, source_raw_faces=source.faces[rows].copy(),
                vertex_raw_ids=output_raw, ring_ids=uv[:, 1].copy(), report=report)

