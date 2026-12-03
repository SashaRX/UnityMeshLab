"""Independent same-oriented finite RAW surface coverage, never two-sided raycasts."""
from __future__ import annotations
from dataclasses import dataclass,asdict
import numpy as np
from shapely.geometry import Polygon
from shapely.ops import unary_union
from .model import MeshData,StageResult
from .connected_planar_cleanup import geometry
from .planar_network import basis


@dataclass(frozen=True)
class OrientationAuditSettings:
    distance_tolerance:float=.002
    normal_dot_tolerance:float=1e-5
    minimum_coverage:float=.999
    def __post_init__(self):
        if not np.isfinite(self.distance_tolerance) or self.distance_tolerance<0:raise ValueError('Invalid distance tolerance')
        if not 0<=self.normal_dot_tolerance<1:raise ValueError('Invalid normal tolerance')
        if not 0<self.minimum_coverage<=1:raise ValueError('Invalid minimum coverage')


def audit_source_orientation(mesh:MeshData,source:MeshData,settings=OrientationAuditSettings(),*,require_coverage=False)->StageResult:
    """Measure candidate finite triangle coverage by same-winding raw surfaces.

    This does not move geometry or equate a coarse proxy envelope with raw source.
    Coverage failure can be valid for an explicitly approximated envelope, but is
    never converted to a pass by flipping normals or accepting reverse faces.
    """
    v=mesh.vertices+mesh.origin;sv=source.vertices+source.origin
    normals,areas=geometry(v,mesh.faces);sn,sa=geometry(sv,source.faces);tris=sv[source.faces]
    records=[];failed=[]
    for i,(n,area) in enumerate(zip(normals,areas)):
        tri=v[mesh.faces[i]];anchor=tri[0];near=np.max(abs((tris-anchor)@n),axis=1)<=settings.distance_tolerance
        parallel=(sn@n)>1-settings.normal_dot_tolerance;reverse=(sn@n)<-1+settings.normal_dot_tolerance
        bb=basis(n);candidate=Polygon(tri@bb)
        def coverage(ids):
            pieces=[Polygon(t@bb) for t in tris[ids]]
            if not pieces or candidate.area<=0:return 0.
            return min(1.,candidate.intersection(unary_union(pieces)).area/candidate.area)
        ids=np.flatnonzero(near&parallel&(sa>0));opposite=np.flatnonzero(near&reverse&(sa>0))
        fraction=coverage(ids);reversed_fraction=coverage(opposite)
        passed=bool(area>0 and fraction>=settings.minimum_coverage)
        if not passed:failed.append(i)
        records.append(dict(face=i,area=float(area),same_oriented_coverage=float(fraction),
                            reverse_oriented_coverage=float(reversed_fraction),source_faces=ids.tolist(),passed=passed))
    report=dict(stage='same-oriented-raw-surface-audit',settings=asdict(settings),passed=not failed,
       input_content_sha256=mesh.digest(),raw_source_content_sha256=source.digest(),failed_faces=failed,
       area=float(areas.sum()),same_oriented_supported_area=float(sum(q['area']*q['same_oriented_coverage'] for q in records)),
       faces=records,geometry_changed=False,
       limitations=['This is raw finite-plane coverage, not whole-model visibility or bake certification.',
                    'A source-derived proxy envelope may fail literal raw coverage; that limitation must be disclosed.'])
    if require_coverage and failed:raise ValueError(f'Same-oriented raw coverage fails on {len(failed)} faces')
    return StageResult(mesh,report)
