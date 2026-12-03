"""Reproducible source-wide profile admission replay; exclusive outputs only."""
import argparse
from collections import Counter
import json
from pathlib import Path
import sys
import time
ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / 'src'))
from structure_proxy.io import sha256, checked_bytes, load_raw_mesh, snapshot_bytes, write_snapshot, load_mesh
from structure_proxy.model import plain, StageResult
from structure_proxy.profile_predicates import json_exact
from structure_proxy.profile_admission import prepare_discovered_profile, assemble_profile_replacements
from structure_proxy.profile_cli import run_profile_cli


def save(path, value):
    with path.open('x', encoding='utf-8') as stream:
        json.dump(plain(value), stream, default=json_exact, indent=2, allow_nan=False)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--source-sha256', required=True)
    parser.add_argument('--inventory', type=Path, required=True)
    parser.add_argument('--inventory-sha256', required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--shape-budget-m', type=float, required=True)
    parser.add_argument('--normal-limit-degrees', type=float, required=True)
    args = parser.parse_args()
    source_path, inventory_path, out = args.source.resolve(), args.inventory.resolve(), args.output.resolve()
    raw, _ = checked_bytes(inventory_path, args.inventory_sha256)
    inventory = json.loads(raw)
    source = load_raw_mesh(source_path, expected_sha256=args.source_sha256)
    if inventory['source_content_sha256'] != source.digest():
        raise ValueError('Inventory belongs to a different source')
    out.mkdir(parents=True, exist_ok=False)
    save(out / 'inputs.json', dict(source=str(source_path), source_sha256=args.source_sha256,
                                  inventory=str(inventory_path), inventory_sha256=args.inventory_sha256,
                                  settings=vars(args) | {'source': str(source_path), 'inventory': str(inventory_path), 'output': str(out)}))
    candidates = sorted((g for g in inventory['groups'] if g['status'] == 'ring-screen-candidate'),
                        key=lambda g: (-g['face_count'], g['group']))
    summaries, entries = [], []
    start = time.monotonic()
    for number, group in enumerate(candidates, 1):
        folder = out / ('group-%06d' % group['group'])
        folder.mkdir()
        record = dict(group=group['group'], source_faces=group['face_count'], source_face_rows=group['source_face_rows'])
        begun = time.monotonic()
        try:
            prepared = prepare_discovered_profile(source, group, level_tolerance=inventory['settings']['level_tolerance'])
            save(folder / 'discovery.json', prepared['report'])
            donor_path = folder / 'donor.npz'
            donor_path.write_bytes(snapshot_bytes(prepared['donor']))
            contract = prepared['contract']
            contract['inputs'] = dict(donor=dict(path='donor.npz', sha256=sha256(donor_path)),
                                      full_source=dict(path=str(source_path), sha256=args.source_sha256, format='raw-indexed-mesh'))
            contract_path = folder / 'component-contract.json'
            save(contract_path, contract)
            if prepared['report']['extraction']['ring_count'] == 2:
                record.update(status='validated-reference-no-interior-knots', finite_contacts=len(contract['finite_contacts']),
                              reason='Both source rings are mandatory open boundaries; no knot is eligible for removal.')
            else:
                receipt = run_profile_cli(contract_path, sha256(contract_path), folder / 'receiver',
                                          shape_budget_m=args.shape_budget_m, normal_limit_degrees=args.normal_limit_degrees,
                                          triangulation='profile_chord')
                result_path = folder / 'receiver' / 'candidate.npz'
                mesh = load_mesh(result_path, expected_sha256=receipt['output_snapshot_sha256'])
                report = json.loads(result_path.with_suffix('.json').read_text())
                record.update(status='admitted-replacement' if len(mesh.faces) < group['face_count'] else 'validated-no-reduction',
                              output_faces=len(mesh.faces), finite_contacts=len(contract['finite_contacts']),
                              surface_bound_m=report['metric']['surface']['maximum_m'],
                              candidate_content_sha256=mesh.digest(), candidate_snapshot_sha256=receipt['output_snapshot_sha256'])
                if record['status'] == 'admitted-replacement':
                    entries.append(dict(contract=contract, result=StageResult(mesh, report)))
        except (ValueError, KeyError) as error:
            record.update(status='rejected', reason=str(error))
            if hasattr(error, 'diagnostics'):
                save(folder / 'rejected-diagnostics.json', error.diagnostics)
                record['unsupported_contact_count'] = error.diagnostics['contact_discovery']['unsupported_contact_count']
        record['elapsed_seconds'] = time.monotonic()-begun
        summaries.append(record)
        save(folder / 'summary.json', record)
        print('%d/%d group=%d faces=%d %s %s seconds=%.2f' % (number, len(candidates), group['group'], group['face_count'], record['status'], record.get('output_faces', record.get('reason', '')), record['elapsed_seconds']), flush=True)
    assembly = None
    if entries:
        result = assemble_profile_replacements(source, entries)
        assembly = write_snapshot(result, out / 'assembly.npz', inputs=[(source_path, args.source_sha256), (inventory_path, args.inventory_sha256)])
    checked_bytes(source_path, args.source_sha256)
    checked_bytes(inventory_path, args.inventory_sha256)
    summary = dict(schema='structure-proxy.source-profile-admission-replay.v1', input_source_sha256=args.source_sha256,
                   input_inventory_sha256=args.inventory_sha256, source_faces=len(source.faces),
                   candidates=len(candidates), statuses=dict(Counter(r['status'] for r in summaries)),
                   reasons=dict(Counter(r['reason'] for r in summaries if r['status'] == 'rejected')),
                   groups=summaries, elapsed_seconds=time.monotonic()-start, source_files_unchanged=True,
                   assembly_created=assembly is not None, admitted_replacements=len(entries),
                   render_validated=False, bake_validated=False, whole_building_generation=False)
    if assembly is not None:
        summary['assembly'] = {key: assembly[key] for key in ('output_faces', 'replacement_faces', 'retained_source_faces', 'replaced_source_faces', 'output_sha256', 'output_content_sha256')}
    save(out / 'summary.json', summary)
    print(json.dumps({k: v for k, v in summary.items() if k != 'groups'}, indent=2), flush=True)


if __name__ == '__main__':
    main()
