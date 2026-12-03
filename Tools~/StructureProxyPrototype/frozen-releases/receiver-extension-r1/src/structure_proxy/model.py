"""Typed immutable indexed mesh contract. Coordinates never establish source adjacency."""
from __future__ import annotations
from dataclasses import dataclass, field
from collections.abc import Mapping
from types import MappingProxyType
import hashlib
import json
import numpy as np


def plain(value):
    """Convert nested reports to JSON-compatible values without mutating them."""
    if isinstance(value, Mapping): return {str(k):plain(v) for k,v in value.items()}
    if isinstance(value, (tuple,list)): return [plain(v) for v in value]
    if isinstance(value, np.ndarray): return value.tolist()
    if isinstance(value, np.generic): return value.item()
    return value


def freeze(value):
    if isinstance(value, Mapping): return MappingProxyType({str(k):freeze(v) for k,v in value.items()})
    if isinstance(value, (list,tuple)): return tuple(freeze(v) for v in value)
    if isinstance(value, np.ndarray): return freeze(value.tolist())
    if isinstance(value, np.generic): return value.item()
    return value


def readonly(value, dtype=None):
    a=np.asarray(value,dtype=dtype)
    if a.dtype.hasobject: raise ValueError('Object arrays are not supported')
    # A bytes-backed copy cannot have its write flag re-enabled by callers.
    return np.frombuffer(a.tobytes(order='C'),dtype=a.dtype).reshape(a.shape)


@dataclass(frozen=True)
class MeshData:
    """vertices are relative to origin; triangles in snapshots are world-space.

    Faces are explicit integer indices. Per-vertex, per-corner and per-face
    attributes are numeric finite arrays. Face attributes are seam constraints.
    Materials may be numeric or strings. Missing channels are never certified.
    lineage identifies original input faces, not reconstructed coordinate buckets.
    """
    vertices: np.ndarray
    faces: np.ndarray
    origin: np.ndarray = field(default_factory=lambda: np.zeros(3))
    materials: np.ndarray | None = None
    corner_attributes: Mapping = field(default_factory=dict)
    vertex_attributes: Mapping = field(default_factory=dict)
    face_attributes: Mapping = field(default_factory=dict)
    provenance: Mapping = field(default_factory=dict)
    lineage: tuple = ()
    face_labels: Mapping = field(default_factory=dict)

    def __post_init__(self):
        raw=np.asarray(self.faces)
        if not np.issubdtype(raw.dtype,np.integer): raise ValueError('Faces must have an integer dtype')
        v=readonly(self.vertices,float);f=readonly(raw,np.int64);o=readonly(self.origin,float)
        if v.ndim!=2 or v.shape[1:]!=(3,) or f.ndim!=2 or f.shape[1:]!=(3,) or not len(f):
            raise ValueError('Expected nonempty indexed vertices (V,3), faces (F,3)')
        if o.shape!=(3,) or not np.isfinite(v).all() or not np.isfinite(o).all() or f.min()<0 or f.max()>=len(v):
            raise ValueError('Invalid positions, origin or indices')
        if any(len(set(t))!=3 for t in f): raise ValueError('Repeated vertex within face')
        for key,a in [('vertices',v),('faces',f),('origin',o)]:object.__setattr__(self,key,a)
        for key,prefix in [('corner_attributes',(len(f),3)),('vertex_attributes',(len(v),)),('face_attributes',(len(f),))]:
            mapped={}
            for name,value in getattr(self,key).items():
                if not isinstance(name,str) or not name or name.startswith('__'):raise ValueError('Invalid reserved attribute name')
                a=readonly(value)
                if a.shape[:len(prefix)]!=prefix or not np.issubdtype(a.dtype,np.number) or not np.isfinite(a).all():
                    raise ValueError(f'{key}/{name}: expected finite numeric shape {prefix} + channels')
                mapped[name]=a
            object.__setattr__(self,key,MappingProxyType(mapped))
        labels={}
        for name,value in self.face_labels.items():
            a=readonly(value)
            if not isinstance(name,str) or not name or a.shape!=(len(f),) or not np.issubdtype(a.dtype,np.integer):raise ValueError('Face provenance labels must be integer (F,) arrays')
            labels[name]=a
        object.__setattr__(self,'face_labels',MappingProxyType(labels))
        if self.materials is not None:
            m=readonly(self.materials)
            if m.shape!=(len(f),):raise ValueError('materials must have one value per face')
            if np.issubdtype(m.dtype,np.number) and not np.isfinite(m).all():raise ValueError('Nonfinite materials')
            object.__setattr__(self,'materials',m)
        lineage=self.lineage or tuple((i,) for i in range(len(f)))
        if len(lineage)!=len(f) or any(not q or any(int(i)!=i or i<0 for i in q) for q in lineage):raise ValueError('Invalid face lineage')
        object.__setattr__(self,'lineage',tuple(tuple(sorted(set(int(i) for i in q))) for q in lineage))
        json.dumps(plain(self.provenance),allow_nan=False)
        object.__setattr__(self,'provenance',freeze(self.provenance))

    @property
    def triangles(self):
        return readonly(self.vertices[self.faces]+self.origin)

    def digest(self):
        """Canonical geometry/channel/lineage hash, independent of path/ZIP metadata."""
        h=hashlib.sha256()
        arrays={'vertices':self.vertices,'faces':self.faces,'origin':self.origin}
        if self.materials is not None:arrays['materials']=self.materials
        for group in ('corner_attributes','vertex_attributes','face_attributes','face_labels'):
            arrays.update({group+'/'+k:v for k,v in getattr(self,group).items()})
        for name,a in sorted(arrays.items()):
            h.update(json.dumps([name,a.dtype.str,a.shape],separators=(',',':')).encode());h.update(a.tobytes())
        h.update(json.dumps(self.lineage,separators=(',',':')).encode())
        return h.hexdigest()


@dataclass(frozen=True)
class StageResult:
    mesh: MeshData
    report: Mapping

    def __post_init__(self):
        json.dumps(plain(self.report),allow_nan=False)
        object.__setattr__(self,'report',freeze(self.report))
