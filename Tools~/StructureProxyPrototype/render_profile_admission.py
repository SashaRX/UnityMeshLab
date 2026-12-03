"""Matched-camera depth-tested diagnostic renders of actual profile artifacts."""
import argparse
import hashlib
import json
from pathlib import Path
import sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont
ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / 'src'))
from structure_proxy.io import load_mesh, load_raw_mesh, sha256

BG = np.array([29, 35, 43], np.uint8)
FONT = 'C:/Windows/Fonts/arial.ttf'

def render(triangles, highlight, bounds, eye, width=780, height=650, wire=False):
    lo, hi = map(np.asarray, bounds)
    direction = np.asarray(eye, float)
    direction /= np.linalg.norm(direction)
    right = np.cross([0., 1., 0.], direction)
    right /= np.linalg.norm(right)
    up = np.cross(direction, right)
    basis = np.array([right, up, direction]).T
    center = (lo + hi) / 2
    corners = np.array([[x,y,z] for x in [lo[0],hi[0]] for y in [lo[1],hi[1]] for z in [lo[2],hi[2]]])
    extent = np.max(np.abs((corners-center) @ basis), axis=0)
    scale = min((width-50)/(2*extent[0]), (height-50)/(2*extent[1]))
    p = (triangles-center) @ basis
    p[:,:,0] = p[:,:,0]*scale+width/2
    p[:,:,1] = -p[:,:,1]*scale+height/2
    normals = np.cross(triangles[:,1]-triangles[:,0], triangles[:,2]-triangles[:,0])
    normals /= np.maximum(np.linalg.norm(normals,axis=1)[:,None], 1e-30)
    light = np.array([.35,.8,.5]); light /= np.linalg.norm(light)
    shade = .35 + .65*np.abs(normals @ light)
    colors = np.where(np.asarray(highlight)[:,None], [245.,179.,61.], [163.,181.,198.])
    colors = np.clip(colors * shade[:,None], 0, 255).astype(np.uint8)
    image = np.tile(BG, (height, width, 1))
    zbuf = np.full((height,width), -np.inf)
    xys = p[:,:,:2]
    low = np.maximum(np.floor(xys.min(1)).astype(int), [0,0])
    high = np.minimum(np.ceil(xys.max(1)).astype(int), [width-1,height-1])
    den = (p[:,1,1]-p[:,2,1])*(p[:,0,0]-p[:,2,0]) + (p[:,2,0]-p[:,1,0])*(p[:,0,1]-p[:,2,1])
    rows = np.flatnonzero(np.all(high >= low, axis=1) & (np.abs(den)>1e-10))
    for i in rows:
        x0,y0 = low[i]; x1,y1 = high[i]
        a,b,c = p[i]
        xx,yy = np.meshgrid(np.arange(x0,x1+1)+.5, np.arange(y0,y1+1)+.5)
        aa = ((b[1]-c[1])*(xx-c[0]) + (c[0]-b[0])*(yy-c[1]))/den[i]
        bb = ((c[1]-a[1])*(xx-c[0]) + (a[0]-c[0])*(yy-c[1]))/den[i]
        cc = 1-aa-bb
        zz = aa*a[2]+bb*b[2]+cc*c[2]
        zb = zbuf[y0:y1+1,x0:x1+1]
        mask = (aa>=-1e-7)&(bb>=-1e-7)&(cc>=-1e-7)&(zz>zb)
        zb[mask] = zz[mask]
        pixels = image[y0:y1+1,x0:x1+1]
        pixels[mask] = colors[i]
        if wire:
            area = abs(den[i])
            edges = [area/max(np.linalg.norm(b[:2]-c[:2]),1e-20), area/max(np.linalg.norm(a[:2]-c[:2]),1e-20), area/max(np.linalg.norm(a[:2]-b[:2]),1e-20)]
            near = np.minimum(np.minimum(aa*edges[0],bb*edges[1]),cc*edges[2]) < .7
            pixels[mask&near] = [12, 18, 23]
    return Image.fromarray(image)


def compare(path, title, left, right, left_selected, right_selected, eye, labels, footnotes, wire, camera_bounds=None):
    points = np.concatenate([left.reshape(-1,3), right.reshape(-1,3)])
    lo,hi = points.min(0),points.max(0)
    pad = np.maximum((hi-lo)*.04,.01)
    bounds = [lo-pad,hi+pad] if camera_bounds is None else list(map(np.asarray,camera_bounds))
    canvas = Image.new('RGB',(1600,880),(19,24,31))
    draw = ImageDraw.Draw(canvas)
    draw.text((18,14),title,font=ImageFont.truetype(FONT,27),fill='white')
    for i,(tris,mask,label) in enumerate([(left,left_selected,labels[0]),(right,right_selected,labels[1])]):
        draw.text((20+i*800,58),label,font=ImageFont.truetype(FONT,21),fill='#ccd8e7')
        canvas.paste(render(tris,mask,bounds,eye,wire=wire),(10+i*800,95))
    for i,line in enumerate(footnotes):
        draw.text((20,762+29*i),line,font=ImageFont.truetype(FONT,19),fill='#e5bf83' if i==0 else '#bac8d6')
    canvas.save(path)
    print(path,flush=True)
    return dict(file=path.name,sha256=sha256(path),eye=eye,bounds=[v.tolist() for v in bounds],
                input_face_counts=[len(left),len(right)],actual_geometry=True,depth_tested=True,matched_camera=True,
                backface_culling=False,wire_edges_actual_triangles=wire,texture_or_bake=False)


def main():
    p=argparse.ArgumentParser();p.add_argument('bundle',type=Path);a=p.parse_args();bundle=a.bundle.resolve()
    inputs=json.loads((bundle/'inputs.json').read_text())
    summary=json.loads((bundle/'summary.json').read_text())
    source=load_raw_mesh(inputs['source'],expected_sha256=inputs['source_sha256'])
    assembly=load_mesh(bundle/'assembly.npz',expected_sha256=summary['assembly']['output_sha256'])
    rows=[r for r in summary['groups'] if r['status']=='admitted-replacement']
    original_selected=np.zeros(len(source.faces),bool)
    for row in rows: original_selected[row['source_face_rows']]=True
    selected=assembly.face_labels['replacement_group']>0
    saved=len(source.faces)-len(assembly.faces)
    out=bundle/'renders';out.mkdir(exist_ok=False);records=[]
    foot=[f'Gray: literal unchanged source remainder. Amber: {len(rows)} source profiles / admitted replacements. Saved: {saved:,} triangles ({100*saved/len(source.faces):.4f}%).',
          'Matched orthographic camera; actual mesh triangles, two-sided depth-tested clay. No clipping, hidden source removal or bake.',
          'Geometry-only diagnostic assembly. Not a whole-building HLOD, source-topology repair, UV transfer or bake-certified asset.']
    for name,eye in [('front',[1.,.65,1.]),('reverse',[-1.,.65,-1.])]:
        records.append(compare(out/(name+'-whole.png'),'UNIVERSITY / PROFILE REPLACEMENT CONTEXT',source.triangles,assembly.triangles,
                               original_selected,selected,eye,[f'ORIGINAL SOURCE: {len(source.faces):,} triangles',f'ASSEMBLY: {len(assembly.faces):,} triangles'],foot,False))
    representative=max(rows,key=lambda r:r['source_faces']-r['output_faces'])
    folder=Path(representative.get('bundle_path',bundle/('group-%06d'%representative['group'])))
    replacement=load_mesh(folder/'receiver/candidate.npz',expected_sha256=representative['candidate_snapshot_sha256'])
    detail=source.triangles[representative['source_face_rows']]
    report=json.loads((folder/'receiver/candidate.json').read_text())
    foot=[f"Isolated profile {representative['group']}: {len(detail)} -> {len(replacement.faces)} triangles. Measured surface bound: {report['metric']['surface']['maximum_m']*1000:.3f} mm.",
          f"25 mm is this run's diagnostic parameter. {len(report['mandatory_contact_proof']['records'])} exact finite source contacts preserved; all {len(source.faces):,} source faces scanned.",
          'All ledge knots and open ends retained. Actual depth-tested triangle edges; no textures. No claim of visual or bake approval.']
    for name,eye in [('front',[1.,.2,1.]),('side',[-1.,.2,1.])]:
        records.append(compare(out/(name+'-profile-detail.png'),'UNIVERSITY / SOURCE-DERIVED PROFILE DETAIL',detail,replacement.triangles,
                               np.ones(len(detail),bool),np.ones(len(replacement.faces),bool),eye,[f'ORIGINAL PROFILE: {len(detail)} triangles',f'ADMITTED REPLACEMENT: {len(replacement.faces)} triangles'],foot,True))
    # Close-up of the strongest measured removal, retaining actual triangles.
    from structure_proxy.profile_cli import load_profile_inputs
    from structure_proxy.profile_chain import extract_profile_chain
    cp=folder/'component-contract.json'
    donor,_,contract,_,_=load_profile_inputs(cp,sha256(cp))
    wanted=set(contract['component_source_face_ids'])
    face_rows=[i for i,q in enumerate(donor.lineage) if q[0] in wanted]
    ref=extract_profile_chain(donor,face_rows,axis=contract['axis'],radial_hint=contract['radial_hint'],level_tolerance=contract['level_tolerance'],geometry_tolerance=contract['geometry_tolerance'])
    strongest=max(report['metric']['history'],key=lambda h:h['surface_bound_m'])
    ring=ref['vertices'][ref['uv'][:,1]==strongest['ring']]
    center=ring.mean(0);radius=max(np.linalg.norm(ring-center,axis=1))
    crop=[center-[radius*1.4,radius*1.15,radius*1.4],center+[radius*1.4,radius*1.15,radius*1.4]]
    notes=[f"Cropped detail around strongest measured knot removal (ring {strongest['ring']}); complete profile remains {len(detail)} -> {len(replacement.faces)} triangles.",
           'Same camera and scale; all profile triangles participate in depth testing. Crop only, no mesh clipping or invented caps.',
           f"Maximum profile surface bound: {report['metric']['surface']['maximum_m']*1000:.3f} mm. Geometry diagnostic, not baked appearance."]
    records.append(compare(out/'strongest-removal-closeup.png','UNIVERSITY / LOCAL FEATURE CHANGE',detail,replacement.triangles,
                           np.ones(len(detail),bool),np.ones(len(replacement.faces),bool),[1.,.15,1.],['ORIGINAL SOURCE / CROPPED DETAIL','REPLACEMENT / SAME CROP'],notes,True,camera_bounds=crop))
    (out/'render-manifest.json').write_text(json.dumps(dict(source_sha256=inputs['source_sha256'],assembly_sha256=summary['assembly']['output_sha256'],renderer_sha256=sha256(__file__),renders=records),indent=2))


if __name__=='__main__':main()

