"""Composable stage wrappers with explicit support contracts and numerical caps."""
from __future__ import annotations
from dataclasses import dataclass, asdict
from collections import Counter
from collections.abc import Callable
import math
import numpy as np
from .model import MeshData, StageResult, plain
from . import connected_planar_cleanup as c
from . import planar_network as p
from .bounded_contact import snap_numerical_contacts
from .surface_validation import validate_surface

ContactSupport=Callable[[dict,np.ndarray,np.ndarray],dict]


def finite_nonnegative(name,value):
    if not math.isfinite(value) or value<0:raise ValueError(f'{name} must be finite and nonnegative')


@dataclass(frozen=True)
class CleanupSettings:
    weld_tolerance: float | None = None
    plane_tolerance: float = 1e-8
    collinear_tolerance: float = 1e-10
    normal_tolerance: float = 1e-10
    attribute_tolerance: float = 1e-10
    def __post_init__(self):
        for name,value in asdict(self).items():
            if value is not None:finite_nonnegative(name,value)
        if self.weld_tolerance is not None and self.weld_tolerance>0.0005:
            raise ValueError('Numerical weld displacement is capped at 0.5 mm')


@dataclass(frozen=True)
class NetworkSettings:
    mode: str = 'exact'
    contact_tolerance: float = 1e-8
    collinear_tolerance: float = 1e-10
    displacement_limit: float = 0.0005
    def __post_init__(self):
        if self.mode not in ('exact','bounded','raw'):raise ValueError('Unknown contact mode')
        for key in ('contact_tolerance','collinear_tolerance','displacement_limit'):finite_nonnegative(key,getattr(self,key))
        if not 0<self.displacement_limit<=0.0005:raise ValueError('Numerical displacement is capped at 0.5 mm')
        if self.contact_tolerance>1e-8 or self.collinear_tolerance>1e-8:
            raise ValueError('Exact contact and collinearity tolerances cannot exceed 1e-8 m')


def attributes(mesh):
    attrs=dict(mesh.corner_attributes)
    attrs.update({'__vertex__'+k:v[mesh.faces] for k,v in mesh.vertex_attributes.items()})
    attrs.update({'__face__'+k:np.repeat(v[:,None],3,axis=1) for k,v in mesh.face_attributes.items()})
    return attrs


def convert(mesh,r,stage):
    corner={k:v for k,v in r.corner_attributes.items() if not k.startswith('__')}
    vertex={};face={}
    for k,original in mesh.vertex_attributes.items():
        if len(r.vertices)!=len(mesh.vertices):raise RuntimeError('New vertex attribute reconstruction is unsupported')
        a=np.array(original,copy=True); values=r.corner_attributes['__vertex__'+k]
        seen={}
        for fi,t in enumerate(r.faces):
            for ci,z in enumerate(t):
                if int(z) in seen and not np.allclose(seen[int(z)],values[fi,ci],atol=1e-10,rtol=0):
                    raise RuntimeError('Inconsistent attribute at shared vertex')
                seen[int(z)]=values[fi,ci];a[z]=values[fi,ci]
        vertex[k]=a
    for k in mesh.face_attributes:
        a=r.corner_attributes['__face__'+k]
        if not np.allclose(a,a[:,0:1],atol=1e-10,rtol=0):raise RuntimeError('Face attribute was interpolated')
        original=mesh.face_attributes[k]
        value=a[:,0].astype(original.dtype)
        if not np.allclose(value,a[:,0],atol=1e-10,rtol=0):raise RuntimeError('Face attribute dtype cannot represent output')
        face[k]=value
    lineage=tuple(tuple(sorted({q for i in ids for q in mesh.lineage[i]})) for ids in r.source_faces)
    labels={k:np.array([a[ids[0]] if len(set(a[ids]))==1 else -1 for ids in r.source_faces],dtype=np.int64) for k,a in mesh.face_labels.items()}
    return MeshData(r.vertices,r.faces,mesh.origin,r.materials,corner,vertex,face,
                    dict(parent=plain(mesh.provenance),stage=stage,input_content_sha256=mesh.digest()),lineage,labels)


def verify_protected(mesh,result,protected):
    # Multiset, oriented coordinate triples and channels: duplicates cannot mask loss.
    def key(m,i):
        parts=[m.triangles[i].tobytes()]
        if m.materials is not None:parts.append(m.materials[i].tobytes())
        for name,a in sorted(m.corner_attributes.items()):parts.extend([name.encode(),a[i].tobytes()])
        for name,a in sorted(m.vertex_attributes.items()):parts.extend([name.encode(),a[m.faces[i]].tobytes()])
        for name,a in sorted(m.face_attributes.items()):parts.extend([name.encode(),a[i].tobytes()])
        return tuple(parts)
    if Counter(key(mesh,i) for i in protected)-Counter(key(result,i) for i in range(len(result.faces))):
        raise RuntimeError('Protected face geometry or attributes changed or disappeared')


def cleanup_mesh(mesh:MeshData, settings:CleanupSettings=CleanupSettings(), *, protected_vertices=())->StageResult:
    protected_vertices=tuple(protected_vertices)
    if settings.weld_tolerance is not None and protected_vertices:
        raise NotImplementedError('Weld with protected vertices is not implemented; disable weld or separate protected geometry')
    if any(not isinstance(i,(int,np.integer)) or i<0 or i>=len(mesh.vertices) for i in protected_vertices):raise ValueError('Invalid protected vertex index')
    before=mesh.digest();attrs=attributes(mesh);f=mesh.faces;weld=None
    if settings.weld_tolerance is not None:
        w=c.safe_weld(mesh.vertices,f,materials=mesh.materials,corner_attributes=attrs,
                      tolerance=settings.weld_tolerance,attribute_tolerance=settings.attribute_tolerance)
        f=w.faces;weld=w.report
    r=c.cleanup(mesh.vertices,f,materials=mesh.materials,corner_attributes=attrs,protected_vertices=protected_vertices,
                plane_tolerance=settings.plane_tolerance,collinear_tolerance=settings.collinear_tolerance,
                normal_tolerance=settings.normal_tolerance,attribute_tolerance=settings.attribute_tolerance)
    result=convert(mesh,r,'connected-cleanup')
    report=dict(stage='connected-cleanup',settings=asdict(settings),input_content_sha256=before,
                output_content_sha256=result.digest(),safe_weld=weld,details=r.report,
                immediate_source_face_map=r.source_faces,source_face_map=result.lineage,
                absent_channels_notice='Absent UV/material/normal channels are not validated.')
    if mesh.digest()!=before:raise RuntimeError('Input mutated')
    return StageResult(result,report)


def network_mesh(mesh:MeshData, settings:NetworkSettings=NetworkSettings(), *, contact_support:ContactSupport|None=None,
                 protected_faces=None)->StageResult:
    if settings.mode=='bounded' and (contact_support is None or protected_faces is None):
        raise ValueError('Bounded mode requires source/producer evidence and an explicit protected-face manifest (possibly empty)')
    if settings.mode=='raw':
        from .source_support import SourceSurfaceSupport
        if not isinstance(contact_support,SourceSurfaceSupport):raise ValueError('raw mode requires SourceSurfaceSupport')
    protected=tuple(() if protected_faces is None else protected_faces)
    if any(not isinstance(i,(int,np.integer)) or i<0 or i>=len(mesh.faces) for i in protected):raise ValueError('Invalid protected face index')
    protected_set=set(protected);before=mesh.digest();attrs=attributes(mesh)
    def support(rec,v,f):
        if any(i in protected_set for ids in rec.get('source_faces',[]) for i in ids):
            return dict(supported=False,kind='protected source faces')
        return dict(supported=False,kind='no supplied source contract') if contact_support is None else contact_support(rec,v,f)
    vv=mesh.vertices;bounded=None
    if settings.mode=='bounded':
        vv,bounded=snap_numerical_contacts(vv,mesh.faces,materials=mesh.materials,corner_attributes=attrs,
                 contact_support=support,displacement_limit=settings.displacement_limit,
                 protected_vertices=np.unique(mesh.faces[list(protected)]) if protected else ())
        if bounded['rollback']:raise RuntimeError('Bounded alignment rejected: '+bounded['rollback'])
    r=p.process(vv,mesh.faces,materials=mesh.materials,corner_attributes=attrs,contact_support=support,
                tolerance=settings.contact_tolerance,collinear_tolerance=max(settings.collinear_tolerance,1e-8) if bounded else settings.collinear_tolerance)
    proof=validate_surface(vv,mesh.faces,r)
    result=convert(mesh,r,'planar-network');verify_protected(mesh,result,protected)
    report=dict(raw_whole_surface_orientation_audited=False,stage='planar-network',settings=asdict(settings),input_content_sha256=before,output_content_sha256=result.digest(),
                details=r.report,finite_surface_proof=proof,bounded_contact=bounded,protected_face_ids=protected,
                protected_faces_checked=len(protected),immediate_source_face_map=r.source_faces,source_face_map=result.lineage,
                original_area=float(c.geometry(mesh.vertices,mesh.faces)[1].sum()),final_area=float(c.geometry(result.vertices,result.faces)[1].sum()),
                absent_channels_notice='Absent UV/material/normal channels are not validated.',
                limitations=['Boundary intervals only; arbitrary interior intersections are not reconstructed.',
                             'Source-derived proxy support is not literal raw-source support.'])
    if mesh.digest()!=before:raise RuntimeError('Input mutated')
    return StageResult(result,report)
