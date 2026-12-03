"""Source-wide discovery inventory, not semantic segmentation or receiver admission.

Exact positions propose groups through unique reciprocal positive-length edges.
They never change indexed topology. Bounded PCA axes and ring incidence provide
screening evidence only; convex cells, exact intersections, full-source contacts,
channel transfer and bake approval remain the downstream extractor's duties.
"""
from collections import Counter, defaultdict
import math
import numpy as np
from .model import MeshData
from .profile_chain import (_literal_receiver, _incidence, _axial_levels,
                            _source_rings, _chain)


class _Partition:
    def __init__(self, n):
        self.parent = list(range(n))

    def root(self, a):
        while self.parent[a] != a:
            self.parent[a] = self.parent[self.parent[a]]
            a = self.parent[a]
        return a

    def join(self, a, b):
        a, b = self.root(a), self.root(b)
        self.parent[max(a, b)] = min(a, b)

    def groups(self):
        groups = defaultdict(list)
        for i in range(len(self.parent)):
            groups[self.root(i)].append(i)
        return list(groups.values())


def _axis_screen(source, rows, level_tolerance):
    # Keep screening linear in the selected group, not groups * full mesh size.
    # This local immutable view is geometry-only and never becomes an output.
    raw_ids, inverse = np.unique(source.faces[rows], return_inverse=True)
    local = MeshData(source.vertices[raw_ids], inverse.reshape(-1, 3),
                     origin=source.origin, lineage=tuple(source.lineage[int(r)] for r in rows))
    vertices, faces, _, _ = _literal_receiver(local, np.arange(len(rows)))
    edges, ends = _incidence(faces, len(vertices))
    centered = vertices - vertices.mean(axis=0)
    values, vectors = np.linalg.eigh(centered.T @ centered / len(vertices))
    scale = float(max(values[-1], 0))
    trials = []
    if scale == 0:
        return [], [], 'zero spatial variance'
    for i in range(3):
        # Repeated eigenvalues do not define a stable geometric direction.
        if any(abs(values[i] - values[j]) <= scale * 1e-8 for j in range(3) if j != i):
            continue
        axis = vectors[:, i]
        axis = axis * (1 if axis[np.argmax(abs(axis))] >= 0 else -1)
        trial = dict(axis=axis.tolist(), variance=float(values[i]))
        try:
            levels, height, bins, spread = _axial_levels(vertices, axis, level_tolerance)
            rings, membership, graph, bands, ring_ends, _ = _source_rings(faces, edges, levels)
            chain, ring_levels = _chain(rings, graph, ring_ends, levels, height)
            if len({len(r) for r in rings}) != 1:
                raise ValueError('unequal ring sizes')
            if {frozenset(e) for e in ends} != {frozenset(rings[chain[0]]), frozenset(rings[chain[-1]])}:
                raise ValueError('open boundaries do not match terminal rings')
            trial.update(status='ring-screen-passed', ring_count=len(rings),
                         angular_count=len(rings[0]), maximum_level_spread=max(spread))
        except ValueError as error:
            trial.update(status='rejected', reason=str(error))
        trials.append(trial)
    passed = [t for t in trials if t['status'] == 'ring-screen-passed']
    return trials, passed, None


def inventory_source_profiles(source, *, level_tolerance=1e-7, maximum_group_faces=10000):
    """Partition every face once; retain local face rows and original lineage.

    Groups may be fragments or merged assemblies, not semantic objects. No fuzzy
    matching, owner IDs, model coordinates, gravity or global axes are selectors.
    A skipped large group is explicitly unassessed, never a negative detection.
    """
    if not math.isfinite(level_tolerance) or level_tolerance <= 0:
        raise ValueError('level_tolerance must be finite and positive')
    if isinstance(maximum_group_faces, bool) or not isinstance(maximum_group_faces, int) or maximum_group_faces < 1:
        raise ValueError('maximum_group_faces must be a positive integer')
    before = source.digest()
    indexed, hypothesis = _Partition(len(source.faces)), _Partition(len(source.faces))
    indexed_edges, geometric_edges = defaultdict(list), defaultdict(list)
    for row, face in enumerate(source.faces):
        for corner in range(3):
            a, b = map(int, (face[corner], face[(corner+1) % 3]))
            indexed_edges[tuple(sorted((a, b)))].append(row)
            pa, pb = tuple(source.vertices[a]), tuple(source.vertices[b])
            geometric_edges[tuple(sorted((pa, pb)))].append((row, pa, pb))
    for uses in indexed_edges.values():
        for row in uses[1:]:
            indexed.join(uses[0], row)
    edge_counts = Counter()
    for (a, b), uses in geometric_edges.items():
        if a == b:
            edge_counts['collapsed'] += 1
        elif len(uses) == 1:
            edge_counts['boundary'] += 1
        elif len(uses) != 2:
            edge_counts['ambiguous_multiplicity'] += 1
        elif uses[0][0] == uses[1][0] or uses[0][1:] != uses[1][1:][::-1]:
            edge_counts['nonreciprocal'] += 1
        else:
            hypothesis.join(uses[0][0], uses[1][0])
            edge_counts['unique_reciprocal'] += 1
    records = []
    for number, rows in enumerate(hypothesis.groups()):
        points = source.vertices[np.unique(source.faces[rows])]
        record = dict(group=number, source_face_rows=rows,
                      source_face_lineage=[list(source.lineage[r]) for r in rows],
                      indexed_component_roots=sorted({indexed.root(r) for r in rows}),
                      face_count=len(rows), bounds_relative=[points.min(0).tolist(), points.max(0).tolist()],
                      axis_trials=[], status='rejected')
        if len(rows) > maximum_group_faces:
            record.update(status='unassessed-size-limit', reason='Group exceeds declared screening limit')
        else:
            try:
                trials, passed, reason = _axis_screen(source, np.asarray(rows), level_tolerance)
                record['axis_trials'] = trials
                record['status'] = 'ring-screen-candidate' if len(passed) == 1 else 'rejected'
                record['reason'] = reason or ('pending full extraction and finite exterior contacts' if len(passed) == 1
                                              else 'no unique PCA axis passes ring screen')
            except ValueError as error:
                record['reason'] = str(error)
        records.append(record)
    states = Counter(r['status'] for r in records)
    face_states = Counter()
    for record in records:
        face_states[record['status']] += record['face_count']
    if source.digest() != before:
        raise ValueError('Source changed during inventory')
    return dict(schema='structure-proxy.source-profile-inventory.v1', source_content_sha256=before,
                source_face_count=len(source.faces), inventoried_face_count=sum(r['face_count'] for r in records),
                indexed_component_count=len(indexed.groups()), hypothesis_group_count=len(records),
                group_status_counts=dict(states), face_status_counts=dict(face_states),
                geometric_edge_counts=dict(edge_counts), groups=records,
                settings=dict(level_tolerance=level_tolerance, maximum_group_faces=maximum_group_faces,
                              maximum_pca_axes_per_group=3, relative_eigenvalue_gap=1e-8),
                source_changed=False, canonical_topology=False, semantic_columns_discovered=False,
                output_receivers_admitted=0, full_source_contact_audit=False, bake_validated=False,
                limitations=['Exact-edge hypotheses may fragment touching or seamed assemblies.',
                             'No grouping across partial edges, gaps, or ambiguous multiplicity.',
                             'PCA is bounded screening, not complete axis discovery.',
                             'Ring incidence alone does not prove convex cells or absence of intersections.',
                             'Full extractor, finite exterior contacts, UV unwrap and bake remain mandatory.'])

