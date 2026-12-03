"""Exact finite contact audits for new receivers; no topology/attribute mutation.

Input source IDs are unique singleton lineage, not owner labels or row guesses.
All contact intervals and outside scans are explicit inputs. Source coordinates
are interpreted as their stored rational values; no shape/contact epsilon exists.
"""
from collections import defaultdict,Counter
import numpy as np
from shapely import STRtree,box
from .profile_predicates import vec,sub,dot,cross,normal,separation,analyze,in_triangle,lower_dimensional_contact


def _identities(source):
    if any(len(row)!=1 for row in source.lineage):raise ValueError('Profile contacts require original singleton source lineage')
    ids=[row[0]for row in source.lineage]
    if len(set(ids))!=len(ids):raise ValueError('Ambiguous original source face identity')
    return ids,{fid:i for i,fid in enumerate(ids)}


def _exact_triangle(triangle,origin):
    o=vec(origin);return tuple(sub(vec(p),o)for p in triangle)


def _points(record):
    points=tuple(vec(p)for p in record['endpoints'])
    if len(points)!=2 or points[0]==points[1]:raise ValueError('Expected a positive-length finite contact segment')
    return points


def verify_source_contacts(source,component_source_face_ids,contacts,*,origin):
    ids,lookup=_identities(source);body=set(component_source_face_ids);tri=source.triangles;seen=set()
    if not body or not body<=set(ids):raise ValueError('Component source identity is outside donor')
    for index,r in enumerate(contacts):
        a,b=r['body_source_face'],r['outside_source_face'];points=_points(r);key=(a,b,frozenset(points))
        if a not in body or b in body or b not in lookup:raise ValueError('Finite contact source face binding invalid')
        if key in seen:raise ValueError('Duplicate finite contact identity')
        seen.add(key)
        aa=_exact_triangle(tri[lookup[a]],origin);bb=_exact_triangle(tri[lookup[b]],origin)
        if not all(in_triangle(p,aa)and in_triangle(p,bb)for p in points):raise ValueError('Finite segment is not exactly supported by both bound source triangles')
        actual=analyze(aa,bb)
        if actual['status']!='contact'or set(actual['witnesses'])!=set(points):raise ValueError('Finite source contact is incomplete or ambiguous')
    return dict(passed=True,finite_segments=len(contacts),endpoint_occurrences=2*len(contacts),source_content_sha256=source.digest(),source_arrays_changed=False)


def _edge_map(faces):
    result=defaultdict(list)
    for i,tri in enumerate(faces):
        for a,b in zip(tri,np.roll(tri,-1)):result[tuple(sorted((int(a),int(b))))].append(i)
    return result


def protected_profile_knots(reference,contacts):
    ids=list(map(int,reference['source_face_ids']));lookup={fid:i for i,fid in enumerate(ids)}
    if len(lookup)!=len(ids):raise ValueError('Ambiguous reference source identity')
    protected=set()
    for r in contacts:
        if r['body_source_face']not in lookup:raise ValueError('Contact source face missing from reference')
        protected.update(map(int,reference['faces'][lookup[r['body_source_face']]]))
    for edge,uses in _edge_map(reference['faces']).items():
        if len(uses)==1:protected.update(edge)
    return protected


def verify_profile_contacts(candidate,contacts,*,origin):
    triangles=np.asarray(candidate['vertices'])[np.asarray(candidate['faces'])];exact=[_exact_triangle(t,origin)for t in triangles];lookup=defaultdict(list)
    if len(candidate['face_sources'])!=len(triangles):raise ValueError('Candidate source provenance missing')
    for i,row in enumerate(candidate['face_sources']):
        for fid in row:lookup[int(fid)].append(i)
    records=[];missing=[]
    for index,r in enumerate(contacts):
        points=_points(r);hits=[i for i in lookup[r['body_source_face']]if all(in_triangle(p,exact[i])for p in points)]
        if not hits:missing.append(index)
        else:records.append(dict(contact=index,source_face_pair=[r['body_source_face'],r['outside_source_face']],candidate_faces=hits,whole_segment_convex_containment=True))
    return dict(passed=not missing,finite_segments_preserved=len(records),endpoints_preserved=2*len(records),missing_contacts=missing,records=records)


def _spatial(triangles):
    low=triangles.min(1);high=triangles.max(1);tree=STRtree(box(low[:,0],low[:,1],high[:,0],high[:,1]));return low,high,tree


def scan_profile_exterior(full_source,component_source_face_ids,candidate,contacts,*,origin):
    source_ids,lookup=_identities(full_source);body=set(component_source_face_ids)
    if not body or not body<=set(source_ids):raise ValueError('Full-source component binding invalid')
    source=full_source.triangles;low,high,tree=_spatial(source);tri=np.asarray(candidate['vertices'])[np.asarray(candidate['faces'])]
    if len(candidate['face_sources'])!=len(tri):raise ValueError('Candidate source provenance missing')
    expected=defaultdict(list)
    for i,r in enumerate(contacts):expected[(r['body_source_face'],r['outside_source_face'])].append((i,frozenset(_points(r))))
    cache={};count=Counter();records=[];new=[];certificates=[];covered=set();pairs=0
    for face,t in enumerate(tri):
        lo,hi=t.min(0),t.max(0);possible=tree.query(box(lo[0],lo[1],hi[0],hi[1]));aa=_exact_triangle(t,origin);na=normal(aa)
        if not any(na):raise ValueError('Candidate contains degenerate triangle')
        for row in sorted(int(i)for i in possible if source_ids[int(i)]not in body and high[int(i),2]>=lo[2]and low[int(i),2]<=hi[2]):
            pairs+=1;fid=source_ids[row]
            if row not in cache:cache[row]=_exact_triangle(source[row],origin)
            bb=cache[row];nb=normal(bb)
            if not any(nb):
                result=lower_dimensional_contact(bb,aa)
                if result['kind']=='separated':count['separations']+=1
                else:new.append(dict(candidate_face=face,outside_source_face=fid,reason='unapproved lower-dimensional contact',result=result))
                continue
            certificate=separation(aa,bb,na,nb)
            if certificate:
                count['separations']+=1;certificates.append(dict(candidate_face=face,outside_source_face=fid,certificate=certificate));continue
            result=analyze(aa,bb);count[result['status']]+=1
            matches=[]
            if result['status']=='contact':
                witnesses=frozenset(result['witnesses'])
                matches=[i for original in candidate['face_sources'][face]for i,points in expected.get((int(original),fid),())if points==witnesses]
            record=dict(candidate_face=face,outside_source_face=fid,matched_original_contacts=matches,**result);records.append(record)
            if not matches:new.append(record)
            covered.update(matches)
    missing=sorted(set(range(len(contacts)))-covered)
    return dict(passed=not new and not missing,scan_complete=True,full_source_face_count=len(source),candidate_face_count=len(tri),outside_source_face_count=len(source)-len(body),
        broadphase_pairs=pairs,aabb_culled_pairs=(len(source)-len(body))*len(tri)-pairs,contacts=count['contact'],separations=count['separations'],ambiguous=count['ambiguous'],
        new_or_changed_contact_count=len(new),missing_original_contact_ids=missing,new_or_changed_contacts=new,contact_records=records,separation_certificates=certificates,
        source_content_sha256=full_source.digest(),source_arrays_changed=False)


def audit_profile_self_intersections(candidate,*,origin=(0,0,0)):
    vertices=np.asarray(candidate['vertices']);faces=np.asarray(candidate['faces']);tri=vertices[faces];low,high,tree=_spatial(tri);exact=[_exact_triangle(t,origin)for t in tri]
    if any(not any(normal(t))for t in exact):return dict(passed=False,unallowed_count=1,unallowed=[dict(reason='degenerate candidate triangle')])
    bad=[];pairs=0;topological=0;separated=0
    def on_segment(p,a,b):
        edge=sub(b,a);v=sub(p,a);return not any(cross(edge,v))and 0<=dot(v,edge)<=dot(edge,edge)
    for i,t in enumerate(tri):
        for j in tree.query(box(low[i,0],low[i,1],high[i,0],high[i,1])):
            j=int(j)
            if j<=i or high[j,2]<low[i,2]or low[j,2]>high[i,2]:continue
            pairs+=1;a,b=exact[i],exact[j]
            if separation(a,b,normal(a),normal(b)):separated+=1;continue
            r=analyze(a,b);common=sorted(set(map(int,faces[i]))&set(map(int,faces[j])));allowed=[sub(vec(vertices[k]),vec(origin))for k in common]
            ok=r['status']=='contact'and ((len(allowed)==1 and all(p==allowed[0]for p in r['witnesses']))or(len(allowed)==2 and all(on_segment(p,*allowed)for p in r['witnesses'])))
            if ok:topological+=1
            else:bad.append(dict(faces=[i,j],shared_vertices=common,result=r))
    return dict(passed=not bad,broadphase_pairs=pairs,separated_pairs=separated,topological_contacts=topological,unallowed_count=len(bad),unallowed=bad)
