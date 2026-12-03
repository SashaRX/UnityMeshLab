"""Offline CLI with explicit evidence, immutable inputs and non-overwriting outputs."""
from __future__ import annotations
from pathlib import Path
import argparse
import json
import numpy as np
from .io import load_mesh,load_raw_mesh,checked_bytes,write_snapshot
from .model import plain
from .stages import CleanupSettings,NetworkSettings,cleanup_mesh,network_mesh
from .source_support import SourceSurfaceSupport
from .top_closure import reviewed_section_with_top,TopClosureSettings
from .reviewed_section import SectionSettings


def parser():
    ap=argparse.ArgumentParser(description=__doc__)
    commands=ap.add_subparsers(dest='command',required=True)
    for name in ('cleanup','network','reviewed-section','audit-source'):
        sub=commands.add_parser(name);sub.add_argument('input',type=Path);sub.add_argument('output',type=Path)
        sub.add_argument('--expected-sha256',required=True)
        if name!='reviewed-section':
            sub.add_argument('--provenance',type=Path);sub.add_argument('--provenance-sha256')
        if name=='cleanup':
            sub.add_argument('--weld-tolerance',type=float)
            sub.add_argument('--plane-tolerance',type=float,default=1e-8)
            sub.add_argument('--collinear-tolerance',type=float,default=1e-10)
        if name=='network':
            sub.add_argument('--mode',choices=['exact','bounded','raw'],default='exact')
            sub.add_argument('--support-contract',choices=['none','proxy-sheet','raw-source'],default='none')
            sub.add_argument('--raw-source',type=Path);sub.add_argument('--raw-source-sha256')
            sub.add_argument('--contract-manifest',type=Path);sub.add_argument('--contract-sha256')
            sub.add_argument('--protected-faces',type=Path);sub.add_argument('--protected-faces-sha256')
            sub.add_argument('--displacement-limit',type=float,default=.0005)
        if name=='audit-source':
            sub.add_argument('--raw-source',type=Path,required=True);sub.add_argument('--raw-source-sha256',required=True)
            sub.add_argument('--require-coverage',action='store_true')
        if name=='reviewed-section':
            sub.add_argument('--region',type=Path,required=True);sub.add_argument('--region-sha256',required=True)
            sub.add_argument('--up',type=float,nargs=3,required=True)
            sub.add_argument('--tolerance',type=float,default=.02)
            sub.add_argument('--lobe-fraction',type=float,default=.75)
            sub.add_argument('--minimum-top-area',type=float,default=.1)
            sub.add_argument('--minimum-coverage',type=float,default=.99)
    return ap


def main(argv=None):
    ap=parser();a=ap.parse_args(argv);inputs=[(a.input,a.expected_sha256)]
    try:
        if any(a.output.with_suffix(ext).exists() for ext in ('.npz','.json','.obj')):raise FileExistsError('Refusing snapshot overwrite')
        producer=None
        if hasattr(a,'provenance') and (a.provenance is not None or a.provenance_sha256 is not None):
            if a.provenance is None or a.provenance_sha256 is None:raise ValueError('Both provenance path and SHA256 are required')
            data,_=checked_bytes(a.provenance,a.provenance_sha256);json.loads(data)
            inputs.append((a.provenance,a.provenance_sha256))
            producer=dict(path=str(a.provenance),sha256=a.provenance_sha256)
        if a.command=='reviewed-section':
            source=load_raw_mesh(a.input,expected_sha256=a.expected_sha256)
            data,_=checked_bytes(a.region,a.region_sha256);region=json.loads(data);inputs.append((a.region,a.region_sha256))
            result=reviewed_section_with_top(source,region['sourceFaceIds'],a.up,
                SectionSettings(tolerance=a.tolerance,lobe_fraction=a.lobe_fraction,minimum_top_area=a.minimum_top_area),
                TopClosureSettings(level_tolerance=a.tolerance,minimum_coverage=a.minimum_coverage))
        else:
            mesh=load_mesh(a.input,expected_sha256=a.expected_sha256)
            if a.command=='audit-source':
                from .orientation_audit import audit_source_orientation
                raw=load_raw_mesh(a.raw_source,expected_sha256=a.raw_source_sha256);inputs.append((a.raw_source,a.raw_source_sha256))
                result=audit_source_orientation(mesh,raw,require_coverage=a.require_coverage)
            elif a.command=='cleanup':
                result=cleanup_mesh(mesh,CleanupSettings(weld_tolerance=a.weld_tolerance,
                       plane_tolerance=a.plane_tolerance,collinear_tolerance=a.collinear_tolerance))
            else:
                support=None;protected=None
                if a.support_contract=='raw-source':
                    if a.raw_source is None or a.raw_source_sha256 is None:raise ValueError('Raw support requires source path and SHA256')
                    raw=load_raw_mesh(a.raw_source,expected_sha256=a.raw_source_sha256);inputs.append((a.raw_source,a.raw_source_sha256))
                    support=SourceSurfaceSupport(raw.vertices+raw.origin-mesh.origin,raw.faces,source_label=str(a.raw_source))
                elif a.raw_source is not None or a.raw_source_sha256 is not None:
                    raise ValueError('Raw source arguments require --support-contract raw-source')
                if a.protected_faces is not None or a.protected_faces_sha256 is not None:
                    if a.protected_faces is None or a.protected_faces_sha256 is None:raise ValueError('Protected manifest path and SHA256 are required')
                    data,_=checked_bytes(a.protected_faces,a.protected_faces_sha256);protected=json.loads(data)['face_ids']
                    inputs.append((a.protected_faces,a.protected_faces_sha256))
                if a.support_contract=='proxy-sheet':
                    from .contracts import ProxySheetContract
                    if producer is None or a.contract_manifest is None or a.contract_sha256 is None or protected is None:
                        raise ValueError('Proxy-sheet support requires hash-checked producer, finite contact contract and explicit protected manifest')
                    data,_=checked_bytes(a.contract_manifest,a.contract_sha256);manifest=json.loads(data);inputs.append((a.contract_manifest,a.contract_sha256))
                    support=ProxySheetContract(manifest,mesh,input_sha256=a.expected_sha256,producer_report_sha256=a.provenance_sha256,
                        protected_faces_sha256=a.protected_faces_sha256,protected_faces=protected,mode=a.mode,displacement_limit=a.displacement_limit)
                elif a.contract_manifest is not None or a.contract_sha256 is not None:
                    raise ValueError('Contract manifest arguments require --support-contract proxy-sheet')
                result=network_mesh(mesh,NetworkSettings(mode=a.mode,displacement_limit=a.displacement_limit),contact_support=support,protected_faces=protected)
        report=plain(result.report)
        if producer is not None:report['producer_provenance']=producer
        from .model import StageResult
        result=StageResult(result.mesh,report);written=write_snapshot(result,a.output,inputs=inputs)
    except (ValueError,KeyError,IndexError,RuntimeError,NotImplementedError,FileExistsError) as exc:
        ap.error(str(exc))
    print(json.dumps(dict(output=str(a.output),sha256=written['output_sha256'],stage=written['stage'],triangles=len(result.mesh.faces),passed=written.get('passed')),indent=2))
    return 0


if __name__=='__main__':raise SystemExit(main())
