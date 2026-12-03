"""Generic source-profile contracts and conservative geometry-only assembly.

Inventory is a proposal, not admission. Radial gauges are coordinate-order
conventions, never semantic selectors. All geometry/contact gates are rerun;
unknown point/area/lower-dimensional contacts fail closed under the v1 contract.
"""
import json
from fractions import Fraction
import numpy as np
from .model import MeshData, StageResult, plain
from .profile_chain import (_literal_receiver, _incidence, _axial_levels,
                            _source_rings, _chain, extract_profile_chain)
from .profile_contacts import scan_profile_exterior, audit_profile_self_intersections
from .profile_pipeline import _validated_contract
from .profile_metric import surface_bound
from .profile_predicates import json_exact, decode_exact


def _subset(source, rows):
    rows = np.asarray(sorted(set(map(int, rows))), dtype=np.int64)
    raw, inverse = np.unique(source.faces[rows], return_inverse=True)
    return MeshData(source.vertices[raw], inverse.reshape(-1, 3), origin=source.origin,
                    materials=None if source.materials is None else source.materials[rows],
                    vertex_attributes={k: v[raw] for k, v in source.vertex_attributes.items()},
                    corner_attributes={k: v[rows] for k, v in source.corner_attributes.items()},
                    face_attributes={k: v[rows] for k, v in source.face_attributes.items()},
                    face_labels={k: v[rows] for k, v in source.face_labels.items()},
                    lineage=tuple(source.lineage[int(i)] for i in rows))


def _radial_hint(source, axis, tolerance):
    vertices, faces, _, _ = _literal_receiver(source, np.arange(len(source.faces)))
    edges, _ = _incidence(faces, len(vertices))
    levels, height, _, _ = _axial_levels(vertices, axis, tolerance)
    rings, _, graph, _, ends, _ = _source_rings(faces, edges, levels)
    chain, _ = _chain(rings, graph, ends, levels, height)
    first = vertices[sorted(rings[chain[0]])]
    center = first.mean(0)
    # Exact lexicographic position chooses only the parameter seam. No world
    # coordinate, source ID, label or axis is hardcoded as a component selector.
    point = min(first, key=tuple)
    hint = point-center
    hint -= np.dot(hint, axis)*axis
    return hint.tolist()


def discover_finite_contacts(full_source, reference, *, origin):
    """Derive exact positive-length v1 contacts from every supplied source face."""
    reference = dict(reference)
    reference['face_sources'] = [[int(i)] for i in reference['source_face_ids']]
    scan = scan_profile_exterior(full_source, reference['source_face_ids'], reference, [], origin=origin)
    contacts, unsupported = [], []
    for record in scan['new_or_changed_contacts']:
        points = record.get('witnesses', [])
        if record.get('status') == 'contact' and len(points) == 2 and points[0] != points[1]:
            contacts.append(dict(body_source_face=int(reference['source_face_ids'][record['candidate_face']]),
                                 outside_source_face=int(record['outside_source_face']), endpoints=points))
        else:
            unsupported.append(record)
    return dict(finite_contacts=contacts, report=dict(
        passed=not unsupported, full_source_face_count=len(full_source.faces), scan_complete=scan['scan_complete'],
        finite_contact_count=len(contacts), unsupported_contact_count=len(unsupported), unsupported_contacts=unsupported,
        broadphase_pairs=scan['broadphase_pairs'], separations=scan['separations'],
        source_content_sha256=scan['source_content_sha256'], source_arrays_changed=False,
        scope='Positive-length exact source triangle intersections only; points, overlaps and degeneracies are not authorized.'))


def prepare_discovered_profile(full_source, group, *, level_tolerance, geometry_tolerance=1e-10,
                               ledge_policy='protect-all-ledge-knots'):
    """Extract a screened source group, derive frame gauge, and bind v1 inputs.

    Raises on unsupported exterior contact; the exception carries a diagnostics
    attribute so rejected geometry is preserved without creating an admission.
    """
    rows = group['source_face_rows']
    if not rows or len(set(rows)) != len(rows) or any(not isinstance(i, int) or isinstance(i, bool) or i < 0 or i >= len(full_source.faces) for i in rows):
        raise ValueError('Inventory has invalid source face rows')
    if [list(full_source.lineage[i]) for i in rows] != group['source_face_lineage']:
        raise ValueError('Inventory source lineage mismatch')
    trials = [t for t in group['axis_trials'] if t['status'] == 'ring-screen-passed']
    if group['status'] != 'ring-screen-candidate' or len(trials) != 1:
        raise ValueError('Inventory requires one unique screened axis')
    axis = np.asarray(trials[0]['axis'], float)
    if axis.shape != (3,) or not np.isfinite(axis).all() or np.linalg.norm(axis) <= 0:
        raise ValueError('Invalid screened axis')
    axis /= np.linalg.norm(axis)
    local = _subset(full_source, rows)
    hint = _radial_hint(local, axis, level_tolerance)
    reference = extract_profile_chain(local, np.arange(len(rows)), axis=axis, radial_hint=hint,
                                      level_tolerance=level_tolerance, geometry_tolerance=geometry_tolerance)
    origin = reference['vertices'].mean(0).tolist()
    discovery = discover_finite_contacts(full_source, reference, origin=origin)
    report = dict(extraction=reference['report'], contact_discovery=discovery['report'],
                  radial_gauge_policy='Lexicographically first source vertex on first ring, relative to ring centroid.',
                  radial_gauge_is_semantic_selector=False,
                  gauge_limitations='Symmetric geometry has no unique rotation-equivariant radial gauge; parameter ties may change under rotation.')
    if not discovery['report']['passed']:
        error = ValueError('Unsupported exact source contacts under positive-length v1 contract')
        error.diagnostics = report
        raise error
    ids = {q[0]: i for i, q in enumerate(full_source.lineage) if len(q) == 1}
    donor_rows = rows + [ids[c['outside_source_face']] for c in discovery['finite_contacts']]
    donor = _subset(full_source, donor_rows)
    contract = dict(schema='structure-proxy.profile-component.v1', mode='new-geometry-profile',
                    donor_content_sha256=donor.digest(), full_source_content_sha256=full_source.digest(),
                    component_source_face_ids=list(map(int, reference['source_face_ids'])),
                    axis=axis.tolist(), radial_hint=hint, level_tolerance=level_tolerance,
                    geometry_tolerance=geometry_tolerance, contact_origin=origin,
                    finite_contacts=discovery['finite_contacts'], ledge_policy=ledge_policy,
                    producer_provenance=dict(discovery='Unique reciprocal exact-edge group and unique PCA ring-screen axis.',
                                             radial_gauge=report['radial_gauge_policy']))
    # Keep the contract directly usable by the existing hash-bound CLI.
    contract = json.loads(json.dumps(plain(contract), default=json_exact, allow_nan=False))
    return dict(donor=donor, contract=contract, report=report)


def assemble_profile_replacements(full_source, entries):
    """Replace disjoint admitted face sets, preserve the rest as literal geometry.

    Reruns extraction, whole-surface distance, exact original contacts, candidate
    self/exterior scans and cross-replacement self intersection. It does not
    certify preexisting whole-source topology or transfer absent render channels.
    """
    if not entries:
        raise ValueError('No profile replacements supplied')
    before = full_source.digest()
    ids = [q[0] for q in full_source.lineage if len(q) == 1]
    if len(ids) != len(full_source.faces) or len(set(ids)) != len(ids):
        raise ValueError('Assembly requires unique singleton original source lineage')
    lookup = {fid: i for i, fid in enumerate(ids)}
    removed = set()
    for entry in entries:
        body = set(entry['contract']['component_source_face_ids'])
        if body & removed:
            raise ValueError('Replacement source scopes overlap')
        if not body or not body <= set(ids):
            raise ValueError('Replacement scope outside full source')
        removed.update(body)
    validated = []
    for entry in entries:
        contract, result = entry['contract'], entry['result']
        body = contract['component_source_face_ids']
        donor_ids = set(body) | {c['outside_source_face'] for c in contract['finite_contacts']}
        donor = _subset(full_source, [lookup[i] for i in donor_ids])
        rows, contacts, origin, _ = _validated_contract(donor, full_source, contract)
        reference = extract_profile_chain(donor, rows, axis=contract['axis'], radial_hint=contract.get('radial_hint'),
                                           level_tolerance=contract['level_tolerance'], geometry_tolerance=contract['geometry_tolerance'])
        metric = decode_exact(plain(result.report['metric']))
        candidate = dict(vertices=result.mesh.vertices + result.mesh.origin, faces=result.mesh.faces,
                         uv=result.mesh.vertex_attributes['profile_parameter'], angular_count=reference['angular_count'],
                         face_sources=[list(q) for q in result.mesh.lineage])
        # Admission only removes source knots; a caller cannot move vertices or
        # reuse another candidate's report to relax that contract at assembly.
        source_knots = {tuple(uv): point for uv, point in zip(reference['uv'], reference['vertices'])}
        parameters = list(map(tuple, candidate['uv']))
        if (len(set(parameters)) != len(parameters) or
                any(uv not in source_knots or not np.array_equal(point, source_knots[uv])
                    for uv, point in zip(parameters, candidate['vertices']))):
            raise ValueError('Assembly candidate is not a literal source knot subset')
        bound = surface_bound(reference, candidate)
        if (bound['maximum_squared_exact'] > Fraction(metric['budget_m'])**2 or bound['flipped_patch_count'] or
                bound['maximum_normal_degrees'] > metric['normal_limit_degrees']):
            raise ValueError('Assembly candidate exceeds declared shape/normal budget')
        if [sorted(q) for q in candidate['face_sources']] != bound['face_sources']:
            raise ValueError('Assembly candidate lineage differs from independently measured overlay')
        reference['face_sources'] = [[int(i)] for i in reference['source_face_ids']]
        source_scan = scan_profile_exterior(full_source, body, reference, contacts, origin=origin)
        candidate_scan = scan_profile_exterior(full_source, body, candidate, contacts, origin=origin)
        self_audit = audit_profile_self_intersections(candidate)
        if not source_scan['passed'] or not candidate_scan['passed'] or not self_audit['passed']:
            raise ValueError('Assembly exact source/contact/intersection gate failed')
        if contract['ledge_policy'] == 'protect-all-ledge-knots':
            ledges = {r for band in reference['report']['bands'] if band['same_axial_level'] for r in band['rings']}
            required = {tuple(p) for p, uv in zip(reference['vertices'], reference['uv']) if int(uv[1]) in ledges}
            actual = set(map(tuple, candidate['vertices'][np.unique(candidate['faces'])]))
            if not required <= actual:
                raise ValueError('Assembly candidate lost protected ledge knots')
        validated.append(dict(source_face_ids=body, output_content_sha256=result.mesh.digest(),
                              source_triangles=len(body), replacement_triangles=len(result.mesh.faces),
                              source_knots_literal=True, surface_bound_m=bound['maximum_m'], reference_exterior_scan=source_scan,
                              candidate_exterior_scan=candidate_scan, self_intersection_audit=self_audit))
    # Conservative cross-replacement gate: even original inter-component point
    # contacts are refused here, since v1 has no joint replacement authorization.
    replacement_vertices, replacement_faces, offset = [], [], 0
    for entry in entries:
        mesh = entry['result'].mesh
        replacement_vertices.append(mesh.vertices + mesh.origin)
        replacement_faces.append(mesh.faces + offset)
        offset += len(mesh.vertices)
    cross_audit = audit_profile_self_intersections(dict(vertices=np.vstack(replacement_vertices), faces=np.vstack(replacement_faces)))
    if not cross_audit['passed']:
        raise ValueError('Cross-replacement intersection needs a joint contract')
    keep = np.asarray([i for i, fid in enumerate(ids) if fid not in removed], np.int64)
    vertices = [full_source.vertices]
    faces = [full_source.faces[keep]]
    lineage = [full_source.lineage[int(i)] for i in keep]
    kinds = [np.zeros(len(keep), dtype=np.int64)]
    offset = len(full_source.vertices)
    for number, entry in enumerate(entries, 1):
        mesh = entry['result'].mesh
        vertices.append(mesh.vertices + mesh.origin - full_source.origin)
        faces.append(mesh.faces + offset)
        lineage.extend(mesh.lineage)
        kinds.append(np.full(len(mesh.faces), number, np.int64))
        offset += len(mesh.vertices)
    mesh = MeshData(np.vstack(vertices), np.vstack(faces), origin=full_source.origin, lineage=tuple(lineage),
                    face_labels={'replacement_group': np.concatenate(kinds)},
                    provenance=dict(mode='geometry-only-profile-replacement-assembly', source_content_sha256=before))
    if not np.array_equal(mesh.triangles[:len(keep)], full_source.triangles[keep]) or full_source.digest() != before:
        raise ValueError('Assembly changed retained source geometry')
    report = dict(schema='structure-proxy.profile-replacement-assembly.v1', passed_geometric_contact_gates=True,
                  source_content_sha256=before, output_content_sha256=mesh.digest(), source_faces=len(ids),
                  replaced_source_faces=len(removed), retained_source_faces=len(keep),
                  replacement_faces=sum(len(e['result'].mesh.faces) for e in entries), output_faces=len(mesh.faces),
                  replacement_count=len(entries), replacements=validated, cross_replacement_audit=cross_audit,
                  retained_source_face_rows=keep.tolist(), unchanged_source_geometry_exact=True,
                  source_arrays_changed=False, source_knots_literal=True, source_channels_transferred=False, canonical_topology=False,
                  whole_source_self_intersections_certified=False, whole_building_generation=False,
                  render_validated=False, bake_validated=False, required_unwrap_and_bake=True,
                  limitations=['Unreplaced source geometry is retained verbatim, not optimized or repaired.',
                               'Geometry-only output: source material, UV and shading channels stay on the original input.',
                               'New replacements have independent indices; no cross-component welding or seam repair.',
                               'Cross-replacement contacts require a joint contract and are conservatively refused.'])
    report = json.loads(json.dumps(plain(report), default=json_exact, allow_nan=False))
    return StageResult(mesh, report)
