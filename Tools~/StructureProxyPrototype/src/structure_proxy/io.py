"""Hash-checked read-only inputs and exclusive, deterministic snapshot outputs."""
from __future__ import annotations
from pathlib import Path
import hashlib
import io
import json
import struct
import zipfile
import numpy as np
from .model import MeshData, StageResult, plain

LEGACY_CORNERS={'uv','uv2','corner_normals','corner_colors'}


def sha256(path):return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def checked_bytes(path,expected_sha256):
    data=Path(path).read_bytes();digest=hashlib.sha256(data).hexdigest()
    if not expected_sha256 or digest.lower()!=expected_sha256.lower():raise ValueError(f'Input SHA256 mismatch: {path}')
    return data,digest


def load_mesh(path,*,expected_sha256):
    raw,digest=checked_bytes(path,expected_sha256)
    with np.load(io.BytesIO(raw),allow_pickle=False) as z:data={k:z[k] for k in z.files}
    if 'vertices' not in data or 'faces' not in data:raise ValueError('Explicit indexed connectivity is required; no coordinate-bucket inference')
    known={'vertices','faces','origin','triangles','plane_ids','materials','lineage_offsets','lineage_values','provenance_json'}|LEGACY_CORNERS
    unknown=[k for k in data if k not in known and not k.startswith(('corner:','vertex:','face:','label:'))]
    if unknown:raise ValueError('Unknown channels require explicit mapping: '+str(unknown))
    corner={k:v for k,v in data.items() if k in LEGACY_CORNERS}
    mappings={prefix:{k.split(':',1)[1]:v for k,v in data.items() if k.startswith(prefix+':')} for prefix in ('corner','vertex','face','label')}
    if set(corner)&set(mappings['corner']):raise ValueError('Duplicate corner channel')
    corner.update(mappings['corner'])
    if 'plane_ids' in data:
        if 'plane_ids' in mappings['label']:raise ValueError('Duplicate plane_ids channel')
        mappings['label']['plane_ids']=data['plane_ids']
    lineage=()
    if ('lineage_offsets' in data)!=('lineage_values' in data):raise ValueError('Incomplete lineage')
    if 'lineage_offsets' in data:
        offsets=data['lineage_offsets'];values=data['lineage_values']
        if not np.issubdtype(offsets.dtype,np.integer) or not np.issubdtype(values.dtype,np.integer) or offsets.shape!=(len(data['faces'])+1,) or offsets[0]!=0 or offsets[-1]!=len(values) or np.any(np.diff(offsets)<1):
            raise ValueError('Malformed lineage')
        lineage=tuple(tuple(values[a:b]) for a,b in zip(offsets[:-1],offsets[1:]))
    provenance=json.loads(str(data['provenance_json'])) if 'provenance_json' in data else {'input_file_sha256':digest}
    mesh=MeshData(data['vertices'],data['faces'],data.get('origin',np.zeros(3)),data.get('materials'),corner,mappings['vertex'],mappings['face'],provenance,lineage,mappings['label'])
    if 'triangles' in data and (data['triangles'].shape!=mesh.triangles.shape or not np.allclose(data['triangles'],mesh.triangles,atol=1e-10,rtol=0)):
        raise ValueError('Indexed triangles disagree with supplied world-space triangles')
    return mesh


def load_raw_mesh(path,*,expected_sha256):
    data,digest=checked_bytes(path,expected_sha256)
    if len(data)<8:raise ValueError('Truncated raw header')
    nv,ni=struct.unpack_from('<ii',data)
    if nv<=0 or ni<=0 or ni%3 or len(data)!=8+12*nv+4*ni:raise ValueError('Invalid raw mesh dimensions')
    v=np.frombuffer(data,'<f4',nv*3,8).reshape(-1,3).astype(float)
    f=np.frombuffer(data,'<i4',ni,8+nv*12).reshape(-1,3)
    return MeshData(v,f,provenance={'raw_file_sha256':digest})


def mesh_arrays(mesh):
    data=dict(vertices=mesh.vertices,faces=mesh.faces,origin=mesh.origin,triangles=mesh.triangles,
              lineage_offsets=np.array([0]+list(np.cumsum([len(q) for q in mesh.lineage])),dtype=np.int64),
              lineage_values=np.array([i for q in mesh.lineage for i in q],dtype=np.int64),
              provenance_json=np.array(json.dumps(plain(mesh.provenance),sort_keys=True,separators=(',',':'))))
    if mesh.materials is not None:data['materials']=mesh.materials
    for prefix,name in [('corner','corner_attributes'),('vertex','vertex_attributes'),('face','face_attributes'),('label','face_labels')]:
        data.update({prefix+':'+k:v for k,v in getattr(mesh,name).items()})
    return data


def snapshot_bytes(mesh):
    """Sorted NPY entries, fixed ZIP timestamps: byte reproducible in one runtime."""
    stream=io.BytesIO()
    with zipfile.ZipFile(stream,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as archive:
        for key,a in sorted(mesh_arrays(mesh).items()):
            entry=io.BytesIO();np.lib.format.write_array(entry,np.asarray(a),allow_pickle=False)
            info=zipfile.ZipInfo(key+'.npy',(1980,1,1,0,0,0));info.compress_type=zipfile.ZIP_DEFLATED
            archive.writestr(info,entry.getvalue())
    return stream.getvalue()


def module_hashes():
    return {p.name:sha256(p) for p in sorted(Path(__file__).parent.glob('*.py'))}


def write_snapshot(result:StageResult,path,*,inputs=()):
    """Never overwrite. JSON is the final completion marker; reports include all stages.

    All destinations are reserved exclusively before bytes are written. An I/O
    failure leaves a clearly incomplete artifact, never a fabricated success.
    inputs is a sequence of (path, expected_sha256), rechecked before and after.
    """
    path=Path(path)
    if path.suffix!='.npz':raise ValueError('Output must have .npz extension')
    outputs=[path,path.with_suffix('.obj'),path.with_suffix('.json')]
    if any(p.exists() for p in outputs):raise FileExistsError('Refusing snapshot overwrite')
    if path.resolve() in {Path(p).resolve() for p,_ in inputs}:raise ValueError('Output aliases an input')
    for p,h in inputs:checked_bytes(p,h)
    raw=snapshot_bytes(result.mesh)
    report=plain(result.report);report.update(output_sha256=hashlib.sha256(raw).hexdigest(),
         module_sha256=module_hashes(),input_files=[dict(path=str(p),sha256=h) for p,h in inputs])
    encoded=json.dumps(report,indent=2,sort_keys=True,allow_nan=False).encode('utf-8')
    obj=''.join('v %.17g %.17g %.17g\n'%tuple(v) for v in result.mesh.vertices+result.mesh.origin)
    obj+=''.join('f %d %d %d\n'%tuple(f) for f in result.mesh.faces+1)
    path.parent.mkdir(parents=True,exist_ok=True);streams=[]
    try:
        for p in outputs:streams.append(p.open('xb'))
        streams[0].write(raw);streams[1].write(obj.encode())
        for p,h in inputs:checked_bytes(p,h)
        streams[2].write(encoded)
    finally:
        for s in streams:s.close()
    return report
