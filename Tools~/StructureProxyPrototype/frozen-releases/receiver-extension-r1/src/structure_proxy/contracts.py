"""Narrow producer-declared finite proxy-sheet contacts, bound to exact artifacts.

This is not a raw-source validator. A caller supplies reviewed source/producer
facts; hashes establish identity, never the truth of those facts. The manifest
limits where that declaration may be used and is independently matched against
actual positive-length input boundary intervals.
"""
from __future__ import annotations
import numpy as np
from .model import freeze,plain
from .planar_network import interval_candidates
from .bounded_contact import numerical_contacts

SCHEMA='structure-proxy.proxy-sheet-contract.v1'


class ProxySheetContract:
    def __init__(self,manifest,mesh,*,input_sha256,producer_report_sha256,protected_faces_sha256,protected_faces,mode,displacement_limit=.0005):
        required={'schema','input_sha256','input_content_sha256','producer_report_sha256','protected_faces_sha256',
                  'protected_face_ids','mode','max_displacement_m','declaration','allowed_contacts'}
        if set(manifest)!=required:raise ValueError('Proxy-sheet contract fields do not match the required schema')
        if manifest['schema']!=SCHEMA:raise ValueError('Unsupported proxy-sheet contract schema')
        for key,value in [('input_sha256',input_sha256),('input_content_sha256',mesh.digest()),
                          ('producer_report_sha256',producer_report_sha256),('protected_faces_sha256',protected_faces_sha256),('mode',mode)]:
            if manifest[key]!=value:raise ValueError('Proxy-sheet contract binding mismatch: '+key)
        if sorted(manifest['protected_face_ids'])!=sorted(protected_faces):raise ValueError('Proxy-sheet protected-face manifest mismatch')
        if not isinstance(manifest['declaration'],str) or not manifest['declaration'].strip():raise ValueError('Explicit producer/source declaration required')
        limit=manifest['max_displacement_m']
        if not isinstance(limit,(int,float)) or not np.isfinite(limit) or not 0<=limit<=.0005:raise ValueError('Invalid contract displacement cap')
        if mode=='bounded' and (limit<=0 or displacement_limit>limit):raise ValueError('Stage displacement exceeds contract cap')
        if mode!='bounded' and limit!=0:raise ValueError('Exact contract cannot permit numerical movement')
        observed=interval_candidates(mesh.vertices,mesh.faces,1e-8)
        if mode=='bounded':observed+=numerical_contacts(mesh.vertices,mesh.faces,limit)
        observed=[q for q in observed if 'reject' not in q]
        contacts=[];protected=set(protected_faces)
        if not isinstance(manifest['allowed_contacts'],list):raise ValueError('allowed_contacts must be a list')
        for rec in manifest['allowed_contacts']:
            if set(rec)!={'source_face_pair','start','end','evidence'}:raise ValueError('Invalid finite contact entry')
            pair=rec['source_face_pair'];a=np.asarray(rec['start'],float);b=np.asarray(rec['end'],float)
            if len(pair)!=2 or any(not isinstance(i,int) or i<0 or i>=len(mesh.faces) for i in pair) or pair[0]==pair[1]:raise ValueError('Invalid contract source face pair')
            if protected.intersection(pair):raise ValueError('Contract attempts to authorize protected faces')
            if a.shape!=(3,) or b.shape!=(3,) or not np.isfinite([a,b]).all() or np.linalg.norm(b-a)<=1e-8:raise ValueError('Invalid finite contact interval')
            if not isinstance(rec['evidence'],str) or not rec['evidence'].strip():raise ValueError('Contact evidence reference/statement is required')
            def same(q):
                return sorted(q['faces'])==sorted(pair) and min(np.linalg.norm(a-q['start'])+np.linalg.norm(b-q['end']),np.linalg.norm(a-q['end'])+np.linalg.norm(b-q['start']))<=2e-8
            if not any(same(q) for q in observed):raise ValueError('Declared interval is not an actual eligible input boundary contact')
            contacts.append((set(pair),a,b,rec['evidence']))
        self.manifest=freeze(manifest);self.contacts=contacts;self.tolerance=max(1e-8,float(limit));self.input_content_sha256=mesh.digest()

    def __call__(self,rec,v,f):
        source=rec.get('source_faces',[[i] for i in rec['faces']]);allowed=[]
        if len(source)!=2:return dict(supported=False,kind='invalid incident provenance')
        for pair,a,b,evidence in self.contacts:
            if not any(x in pair for x in source[0]) or not any(x in pair for x in source[1]):continue
            if not any(x!=y and {x,y}==pair for x in source[0] for y in source[1]):continue
            delta=b-a;length=np.linalg.norm(delta);direction=delta/length;ok=True
            for point in (rec['start'],rec['end']):
                q=np.asarray(point)-a;t=float(q@direction)
                if np.linalg.norm(q-t*direction)>self.tolerance or t< -self.tolerance or t>length+self.tolerance:ok=False
            if ok:allowed.append(evidence)
        return dict(supported=bool(allowed),kind='producer-declared finite proxy-sheet allowlist; not literal raw support',
                    matching_evidence=allowed,input_content_sha256=self.input_content_sha256,
                    producer_report_sha256=self.manifest['producer_report_sha256'])
