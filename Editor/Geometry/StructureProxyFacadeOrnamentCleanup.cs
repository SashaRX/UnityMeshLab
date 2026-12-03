using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Explicit diagnostic retirement of small facade-mounted source detail. Source
    /// families classify the operation; every removed CURRENT triangle must independently fit the
    /// finite unchanged backing. Claims remain support associations, never fabricated ancestry.</summary>
    internal static class StructureProxyFacadeOrnamentCleanup
    {
        internal const int Revision=2;
        [Serializable] internal sealed class Options
        {
            public bool Enabled,RefineProtectionForRepeatedOrnaments;
            public float MaximumStripOutwardReach=1.5f,MaximumStripInwardReach=2f,MinimumStripAspect=3,MaximumStripMinorHeightFraction=.1f,MaximumStripReachMinorRatio=2;
            public float MaximumThinNormalFraction=.2f,MaximumThinOutwardFraction=.25f,MaximumThinSpanHeightFraction=.25f;
            public float MaximumVerifiedCornerOverflow=.35f,SourceBoundsReserve=.055f,NumericalReserve=1e-5f,MaximumBackingPlaneResidual=.025f;
            public int MaximumWork=20000000,MaximumOwnerTriangles=10000;
            public int[] ReservedSourceTriangleIds=Array.Empty<int>(),ImmutableCurrentTriangleIds=Array.Empty<int>();
        }
        [Serializable] internal sealed class Decision
        {
            public string Id,Role,Reason;public int OwnerId,SourceTriangles,RetiredCurrentTriangles,RefinedProtectedTriangles;
            public bool Selected,CompleteOwner,Protected,StrictFiniteBacking,RepeatCertified;
            public int[] SourceTriangleIds=Array.Empty<int>(),OwnerIds=Array.Empty<int>();public string[] BackingPatchIds=Array.Empty<string>();
            public float ProjectedWidth,ProjectedHeight,NormalThickness,MaximumOutwardReach,MaximumInwardReach,MaximumBackingPlaneResidual;
        }
        [Serializable] internal sealed class Report
        {
            public bool Completed,DiagnosticOnly=true,RawSourceEquivalent;public string Conflict;
            public long Work;public int BeforeTriangles,AfterTriangles,RetiredTriangles,RefinedProtectedTriangles,UnchangedProtectedTriangles;
            public int[] RemovedCurrentTriangleIds=Array.Empty<int>(),RefinedProtectedCurrentTriangleIds=Array.Empty<int>();
            public Decision[] Decisions=Array.Empty<Decision>();
            public Retirement[] Retirements=Array.Empty<Retirement>();
            public string Scope="Source-classified facade ornament policy, not a global surface-distance relaxation. Only individually finite-backed legacy triangles retire; generated/explicitly immutable/backing geometry stays exact. Protection refinement needs a complete repeated-source certificate and strict backing on both instances. Source claims are retained/transferred as support associations. No material bake or all-view equivalence is claimed.";
        }
        [Serializable] internal sealed class Retirement
        {
            public int CurrentTriangleId,OwnerId,WitnessOwnerId=-1;public string FamilyId,BackingPatchId;
            public bool RefinedProtection,SourceMembershipAccepted,FiniteBackingCoverageAccepted;
        }
        internal sealed class Candidate
        {
            internal StructureProxyResult Result;internal int[] OriginalCurrentTriangleIds;
            internal StructureProxyRepeatedOrnamentEvidence.Evidence[] ProtectionEvidence;
        }
        sealed class Budget
        {
            internal long Used;readonly long limit;readonly CancellationToken token;
            internal Budget(int maximum,CancellationToken cancellation){limit=maximum;token=cancellation;}
            internal void Add(long amount){token.ThrowIfCancellationRequested();Used+=amount;if(Used>limit)throw new InvalidOperationException("Facade ornament work budget exhausted.");}
            internal void Take(){token.ThrowIfCancellationRequested();if(++Used>limit)throw new InvalidOperationException("Facade ornament work budget exhausted.");}
        }
        sealed class Backing
        {
            internal string Id;internal Vector3 N,T,Up;internal float D,Low,High,Bottom,Top,ArchitecturalHeight,PlaneResidual;internal int[] Faces;
            internal Vector3[] P;internal StructureProxyFiniteSurfaceUnion.Prepared Prepared;
        }
        sealed class Family
        {
            internal int Owner;internal int[] Faces;internal Bounds Bounds;internal bool Complete,Protected;
            internal Backing Backing;internal Backing[] Chain;internal Decision Decision;internal float Limit,Outward,Inward;
            internal StructureProxyRepeatedOrnamentEvidence.Evidence Repeat;
        }
        internal static bool TryBuild(StructureProxyInput source,StructureProxyResult current,StructureProxySettings policy,Options options,CancellationToken token,out Candidate candidate,out Report report)
        {
            candidate=null;report=new Report();var decisions=new List<Decision>();Budget budget=null;
            try {
                Need(options!=null&&options.Enabled&&options.MaximumWork>0,"Explicit ornament-cleanup opt-in required.");Validate(options);
                Need(source?.Positions!=null&&source.Indices!=null&&source.SourceTriangleIds?.Length==source.Indices.Length/3&&source.FaceOwners?.Length==source.SourceTriangleIds.Length&&source.Owners!=null&&source.Nodes!=null,"Complete source geometry and owner metadata required.");
                Need(current?.Positions!=null&&current.Indices!=null&&current.TrianglePatchIds?.Length==current.Indices.Length/3&&current.Patches!=null&&current.PersistentEvidence?.PatchSourceTriangleIds?.Length==current.Patches.Length&&current.PersistentEvidence.PatchOwnerIds?.Length==current.Patches.Length&&policy!=null,"Complete current geometry/provenance required.");
                budget=new Budget(options.MaximumWork,token);var lookup=source.SourceTriangleIds.Select((id,face)=>(id,face)).ToDictionary(x=>x.id,x=>x.face);
                var sourceByOwner=Enumerable.Range(0,source.FaceOwners.Length).GroupBy(f=>source.FaceOwners[f]).ToDictionary(g=>g.Key,g=>g.ToArray());
                var patchKinds=current.Patches.GroupBy(p=>p.Id).ToDictionary(g=>g.Key,g=>g.First().GeometryKind);
                var patchClaims=new Dictionary<string,HashSet<int>>(StringComparer.Ordinal);
                for(int i=0;i<current.Patches.Length;i++){budget.Take();var ids=current.PersistentEvidence.PatchSourceTriangleIds[i];Need(ids!=null&&ids.All(lookup.ContainsKey),"Unknown source claim.");if(!patchClaims.TryGetValue(current.Patches[i].Id,out var set))patchClaims.Add(current.Patches[i].Id,set=new HashSet<int>());set.UnionWith(ids);}
                var backings=ReadBackings(current,source.Up.normalized,options,budget,token);Need(backings.Count>0,"No finite opaque facade backing is available.");
                var backingIds=new HashSet<string>(backings.Select(b=>b.Id));var reserved=new HashSet<int>(options.ReservedSourceTriangleIds??Array.Empty<int>());
                var immutable=new HashSet<int>(options.ImmutableCurrentTriangleIds??Array.Empty<int>());Need(immutable.All(i=>i>=0&&i<current.TriangleCount),"Unknown immutable triangle.");
                var families=new List<Family>();
                foreach(var pair in sourceByOwner.OrderBy(p=>p.Key)) {
                    budget.Take();if(pair.Key<0||pair.Key>=source.Owners.Length||pair.Value.Length>options.MaximumOwnerTriangles)continue;
                    if(pair.Value.Any(f=>reserved.Contains(source.SourceTriangleIds[f])))continue;
                    var whole=Classify(source,pair.Key,pair.Value,true,backings,policy,options,budget,token);decisions.Add(whole.Decision);
                    if(whole.Decision.Selected){families.Add(whole);continue;}
                    if(whole.Protected)continue;
                    float height=backings.Max(b=>b.Top-b.Bottom)*options.MaximumStripMinorHeightFraction;
                    foreach(var component in ShortHeightComponents(source,pair.Value,height,budget)) {
                        if(component.Length==pair.Value.Length||component.Length<2)continue;var family=Classify(source,pair.Key,component,false,backings,policy,options,budget,token);decisions.Add(family.Decision);if(family.Decision.Selected&&family.Decision.Role=="SlenderFacadeBand")families.Add(family);
                    }
                }
                AddTouchingBands(source,families,decisions,backings,policy,options,budget,token);
                var wholeEligible=families.Where(f=>f.Complete&&f.Decision.StrictFiniteBacking).ToDictionary(f=>f.Owner);
                // A mixed support association containing unclassified protected source geometry is
                // not a permission to retire its distant fragments. Keep it intact until a separate
                // spatial provenance refinement has been certified; no model-specific fracture IDs.
                var uncertainProtectedOwners=new HashSet<int>(sourceByOwner.Where(pair=>!wholeEligible.ContainsKey(pair.Key)&&Protected(BoundsOf(pair.Value.SelectMany(f=>Triangle(source.Positions,source.Indices,f)).ToArray()),policy.Regions)).Select(pair=>pair.Key));
                var mixedProtectedPatches=new HashSet<string>(patchClaims.Where(pair=>pair.Value.Any(id=>uncertainProtectedOwners.Contains(source.FaceOwners[lookup[id]]))).Select(pair=>pair.Key));
                var repeatTried=new HashSet<int>();
                foreach(var family in families.Where(f=>f.Protected)) {
                    family.Decision.Selected=false;
                    family.Decision.Reason="Protection refinement is deferred until an individually attributable current triangle has complete strict backing.";
                }
                var chosen=families.Where(f=>f.Decision.Selected||(f.Protected&&options.RefineProtectionForRepeatedOrnaments&&f.Complete&&f.Decision.StrictFiniteBacking)).ToArray();
                var candidatesByPatch=patchClaims.ToDictionary(pair=>pair.Key,pair=>chosen.Where(f=>f.Decision.SourceTriangleIds.Any(pair.Value.Contains)).ToArray());
                var removed=new Dictionary<int,Family>();var refined=new List<int>();var retirements=new List<Retirement>();
                for(int face=0;face<current.TriangleCount;face++) {
                    budget.Take();string id=current.TrianglePatchIds[face];if(immutable.Contains(face)||backingIds.Contains(id)||mixedProtectedPatches.Contains(id)||GeneratedKind(patchKinds[id]))continue;
                    var triangle=Triangle(current.Positions,current.Indices,face);bool protect=Protected(BoundsOf(triangle),policy.Regions);var claims=patchClaims[id];
                    foreach(var family in candidatesByPatch[id]) {
                        budget.Take();if(protect&&!family.Protected)continue;if(!family.Decision.SourceTriangleIds.Any(claims.Contains)||!InsideExpandedBounds(triangle,family.Bounds,family.Protected?Math.Min(options.SourceBoundsReserve,1e-4f):options.SourceBoundsReserve))continue;
                        // Ambiguous nearby claims from another unclassified owner cannot authorize deletion.
                        bool ambiguous=false;foreach(int claim in claims){budget.Take();int sf=lookup[claim];if(Array.IndexOf(family.Decision.SourceTriangleIds,claim)>=0)continue;if(BoundsOf(Triangle(source.Positions,source.Indices,sf)).Intersects(BoundsOf(triangle))){ambiguous=true;break;}}
                        if(ambiguous)continue;
                        if(!FamilyCover(triangle,family,backings,!protect&&family.Decision.Role=="SlenderFacadeBand",options,budget,token,out _,out var usedBacking))continue;
                        if(family.Protected&&!EnsureRepeat(source,family,families,wholeEligible,repeatTried,policy,options,budget,token))continue;
                        removed.Add(face,family);retirements.Add(new Retirement{CurrentTriangleId=face,OwnerId=family.Owner,WitnessOwnerId=family.Repeat?.WitnessOwnerId??-1,FamilyId=family.Decision.Id,BackingPatchId=usedBacking.Id,RefinedProtection=protect,SourceMembershipAccepted=true,FiniteBackingCoverageAccepted=true});family.Decision.RetiredCurrentTriangles++;if(protect){refined.Add(face);family.Decision.RefinedProtectedTriangles++;}break;
                    }
                }
                var result=Assemble(source,current,patchClaims,removed,lookup,budget,out var origins);candidate=new Candidate{Result=result,OriginalCurrentTriangleIds=origins,ProtectionEvidence=chosen.Where(f=>f.Repeat!=null&&f.Decision.RefinedProtectedTriangles>0).Select(f=>f.Repeat).ToArray()};
                report.Retirements=retirements.ToArray();report.BeforeTriangles=current.TriangleCount;report.AfterTriangles=result.TriangleCount;report.RetiredTriangles=removed.Count;report.RefinedProtectedTriangles=refined.Count;report.RemovedCurrentTriangleIds=removed.Keys.OrderBy(i=>i).ToArray();report.RefinedProtectedCurrentTriangleIds=refined.ToArray();report.UnchangedProtectedTriangles=origins.Count(f=>Protected(BoundsOf(Triangle(current.Positions,current.Indices,f)),policy.Regions));report.Completed=true;report.Conflict="";return true;
            } catch(InvalidOperationException ex){candidate=null;report.Conflict=ex.Message;return false;}finally{report.Work=budget?.Used??0;report.Decisions=decisions.ToArray();}
        }
        static void AddTouchingBands(StructureProxyInput source,List<Family> families,List<Decision> decisions,List<Backing> walls,StructureProxySettings policy,Options options,Budget budget,CancellationToken token)
        {
            var horizontal=families.Where(f=>!f.Protected&&f.Decision.Selected&&f.Decision.Role=="SlenderFacadeBand"&&f.Decision.ProjectedWidth>=f.Decision.ProjectedHeight*options.MinimumStripAspect).ToArray();var pending=new HashSet<Family>(horizontal);
            while(pending.Count>0){var seed=horizontal.First(pending.Contains);pending.Remove(seed);var group=new List<Family>{seed};for(int i=0;i<group.Count;i++)foreach(var other in horizontal){budget.Take();if(!pending.Contains(other)||!BandTouches(group[i],other,options))continue;pending.Remove(other);group.Add(other);}if(group.Count<2)continue;var faces=group.SelectMany(f=>f.Faces).Distinct().OrderBy(f=>f).ToArray();var merged=Classify(source,seed.Owner,faces,false,walls,policy,options,budget,token);if(merged.Protected||!merged.Decision.Selected)continue;merged.Decision.Id="joined-"+merged.Decision.Id;decisions.Add(merged.Decision);families.Add(merged);}
        }
        static bool BandTouches(Family a,Family b,Options options)
        {
            if(Vector3.Dot(a.Backing.N,b.Backing.N)<.999f||Math.Abs(a.Backing.D-b.Backing.D)>.055f)return false;float ay=Vector3.Dot(a.Bounds.center,a.Backing.Up),by=Vector3.Dot(b.Bounds.center,a.Backing.Up);if(Math.Abs(ay-by)>.055f||Math.Abs(a.Decision.ProjectedHeight-b.Decision.ProjectedHeight)>.055f)return false;var expanded=a.Bounds;expanded.Expand(options.SourceBoundsReserve*2);return expanded.Intersects(b.Bounds);
        }
        static bool EnsureRepeat(StructureProxyInput source,Family family,List<Family> families,Dictionary<int,Family> eligible,HashSet<int> tried,StructureProxySettings policy,Options options,Budget budget,CancellationToken token)
        {
            if(family.Repeat!=null)return true;if(!options.RefineProtectionForRepeatedOrnaments||!tried.Add(family.Owner))return false;
            var owner=source.Owners[family.Owner];
            foreach(var witness in families.Where(f=>!f.Protected&&f.Complete&&f.Decision.StrictFiniteBacking&&source.Owners[f.Owner].SourceMeshId==owner.SourceMeshId&&source.Owners[f.Owner].GeometrySignature==owner.GeometrySignature)) {
                budget.Take();bool certified=StructureProxyRepeatedOrnamentEvidence.TryCertify(source,family.Owner,witness.Owner,policy.Regions,id=>eligible.ContainsKey(id),Math.Max(1,options.MaximumWork-(int)budget.Used),token,out var evidence);budget.Add(evidence.Work);if(!certified)continue;
                family.Repeat=evidence;family.Decision.RepeatCertified=true;family.Decision.Selected=true;family.Decision.Reason="Complete repeated source instance and strict finite backing permit this limited protection refinement.";return true;
            }
            family.Decision.Reason="No complete exact unprotected equivalent passed the source certificate and strict ornament classifier.";return false;
        }
        static Family Classify(StructureProxyInput source,int owner,int[] faces,bool complete,List<Backing> backings,StructureProxySettings policy,Options options,Budget budget,CancellationToken token)
        {
            var p=faces.SelectMany(f=>Triangle(source.Positions,source.Indices,f)).ToArray();var family=new Family{Owner=owner,Faces=faces,Complete=complete,Bounds=BoundsOf(p)};family.Protected=Protected(family.Bounds,policy.Regions);
            var decision=new Decision{Id="ornament:"+owner+":"+source.SourceTriangleIds[faces[0]],OwnerId=owner,SourceTriangles=faces.Length,SourceTriangleIds=faces.Select(f=>source.SourceTriangleIds[f]).OrderBy(x=>x).ToArray(),OwnerIds=faces.Select(f=>source.FaceOwners[f]).Distinct().OrderBy(x=>x).ToArray(),CompleteOwner=complete,Protected=family.Protected,Reason="No finite facade-backed ornamental shape passed."};family.Decision=decision;
            foreach(var wall in backings.OrderBy(b=>Math.Abs(Vector3.Dot(family.Bounds.center,b.N)-b.D))) {
                budget.Take();float x0=p.Min(q=>Vector3.Dot(q,wall.T)),x1=p.Max(q=>Vector3.Dot(q,wall.T)),y0=p.Min(q=>Vector3.Dot(q,wall.Up)),y1=p.Max(q=>Vector3.Dot(q,wall.Up)),d0=p.Min(q=>Vector3.Dot(q,wall.N)-wall.D),d1=p.Max(q=>Vector3.Dot(q,wall.N)-wall.D);
                float width=x1-x0,height=y1-y0,minor=Math.Min(width,height),major=Math.Max(width,height),wallHeight=wall.ArchitecturalHeight;if(minor<=1e-5||wallHeight<=0||y0<wall.Bottom-options.NumericalReserve||y1>wall.Top+options.NumericalReserve)continue;
                bool strip=major/minor>=options.MinimumStripAspect&&minor<=wallHeight*options.MaximumStripMinorHeightFraction&&d1<=Math.Min(options.MaximumStripOutwardReach,minor*options.MaximumStripReachMinorRatio)&&-d0<=options.MaximumStripInwardReach;
                bool thin=major<=wallHeight*options.MaximumThinSpanHeightFraction&&(d1-d0)<=minor*options.MaximumThinNormalFraction&&d1<=minor*options.MaximumThinOutwardFraction&&-d0<=minor*options.MaximumThinOutwardFraction;
                if(!strip&&!thin)continue;decision.Reason="Ornamental dimensions passed, but complete finite backing did not.";bool strict=true,covered=true;float limit=thin?minor*options.MaximumThinOutwardFraction:Math.Max(options.MaximumStripOutwardReach,options.MaximumStripInwardReach);
                family.Backing=wall;family.Chain=thin?new[]{wall}:ConnectedChain(wall,backings,options,budget);family.Limit=limit;family.Outward=thin?minor*options.MaximumThinOutwardFraction:Math.Min(options.MaximumStripOutwardReach,minor*options.MaximumStripReachMinorRatio);family.Inward=thin?minor*options.MaximumThinOutwardFraction:options.MaximumStripInwardReach;
                var supported=new List<int>();foreach(int face in faces){budget.Take();if(!FamilyCover(Triangle(source.Positions,source.Indices,face),family,backings,strip&&!family.Protected,options,budget,token,out bool exact,out _)){covered=false;continue;}supported.Add(face);strict&=exact;}
                if(!covered){if(family.Protected||!strip||supported.Count<2)continue;family.Faces=supported.ToArray();family.Complete=false;decision.CompleteOwner=false;decision.SourceTriangles=supported.Count;decision.SourceTriangleIds=supported.Select(f=>source.SourceTriangleIds[f]).OrderBy(x=>x).ToArray();family.Bounds=BoundsOf(supported.SelectMany(f=>Triangle(source.Positions,source.Indices,f)).ToArray());strict=false;}
decision.Selected=true;decision.Role=thin?"ThinFacadeDetail":"SlenderFacadeBand";decision.Reason=covered?"Source shape and complete finite backing passed; current triangles require independent retirement proof.":"Whole source shape is ornamental; only its independently finite-backed source faces are admitted. The remainder stays outside this unprotected-only domain.";decision.ProjectedWidth=width;decision.ProjectedHeight=height;decision.NormalThickness=d1-d0;decision.MaximumOutwardReach=Math.Max(0,d1);decision.MaximumInwardReach=Math.Max(0,-d0);decision.MaximumBackingPlaneResidual=family.Chain.Max(w=>w.PlaneResidual);decision.StrictFiniteBacking=strict;decision.BackingPatchIds=family.Chain.Select(w=>w.Id).ToArray();family.Backing=wall;family.Limit=limit;break;
            }
            return family;
        }
        static List<Backing> ReadBackings(StructureProxyResult current,Vector3 up,Options options,Budget budget,CancellationToken token)
        {
            var result=new List<Backing>();float architecturalHeight=current.Positions.Max(p=>Vector3.Dot(p,up))-current.Positions.Min(p=>Vector3.Dot(p,up));
            foreach(var group in Enumerable.Range(0,current.Patches.Length).Where(i=>BackingKind(current.Patches[i].GeometryKind)).GroupBy(i=>current.Patches[i].Id)) {
                budget.Take();var patchFaces=Enumerable.Range(0,current.TriangleCount).Where(f=>current.TrianglePatchIds[f]==group.Key).ToArray();if(patchFaces.Length==0)continue;
                foreach(var faces in ConnectedCurrentComponents(current,patchFaces,budget)){
                var p=faces.SelectMany(f=>Triangle(current.Positions,current.Indices,f)).ToArray();var n=current.Patches[group.First()].Normal;n=(n-up*Vector3.Dot(n,up)).normalized;if(n.sqrMagnitude<.9f)continue;var t=Vector3.Cross(up,n).normalized;float d=p.Average(q=>Vector3.Dot(q,n));
                float residual=p.Max(q=>Math.Abs(Vector3.Dot(q,n)-d));if(residual>options.MaximumBackingPlaneResidual)continue;
                float rectangle=(p.Max(q=>Vector3.Dot(q,t))-p.Min(q=>Vector3.Dot(q,t)))*(p.Max(q=>Vector3.Dot(q,up))-p.Min(q=>Vector3.Dot(q,up)));double occupied=0;for(int k=0;k<p.Length;k+=3)occupied+=Math.Abs(Vector3.Dot(Vector3.Cross(p[k+1]-p[k],p[k+2]-p[k]),n))*.5;
                // Disconnected decorative strips can carry the legacy opaque label. They are not
                // a continuous supporting facade and must not make themselves immutable backings.
                if(rectangle<=1e-8||occupied<rectangle*.8||p.Max(q=>Vector3.Dot(q,up))-p.Min(q=>Vector3.Dot(q,up))<architecturalHeight*.15f)continue;
                bool folded=false;for(int k=0;k<p.Length;k+=3){var cross=Vector3.Cross(p[k+1]-p[k],p[k+2]-p[k]);if(cross.sqrMagnitude>1e-14&&Math.Abs(Vector3.Dot(cross.normalized,n))<.995f){folded=true;break;}}if(folded)continue;
                // Affine projection preserves the actual finite triangular footprint and every hole.
                // A projected point has a corresponding point on its original triangle within the
                // maximum vertex plane residual. Charge that residual to each coverage bound.
                var projected=p.Select(q=>q-n*(Vector3.Dot(q,n)-d)).ToArray();
                bool preparedOk=StructureProxyFiniteSurfaceUnion.TryPrepare(projected,Enumerable.Range(0,p.Length).ToArray(),new StructureProxyFiniteSurfaceUnion.Options{NumericalReserve=options.NumericalReserve},token,out var prepared,out var preparation);budget.Add(preparation.Work);if(!preparedOk)continue;
                result.Add(new Backing{Id=group.Key,P=p,Faces=faces,N=n,T=t,Up=up,D=d,Low=p.Min(q=>Vector3.Dot(q,t)),High=p.Max(q=>Vector3.Dot(q,t)),Bottom=p.Min(q=>Vector3.Dot(q,up)),Top=p.Max(q=>Vector3.Dot(q,up)),Prepared=prepared,PlaneResidual=residual});
                }
            }
            foreach(var wall in result){var group=result.Where(b=>Vector3.Dot(wall.N,b.N)>.99f&&Math.Abs(wall.D-b.D)<=options.MaximumVerifiedCornerOverflow).ToArray();wall.ArchitecturalHeight=group.Max(b=>b.Top)-group.Min(b=>b.Bottom);}
            return result;
        }
        static IEnumerable<int[]> ConnectedCurrentComponents(StructureProxyResult current,int[] faces,Budget budget)
        {
            var incident=new Dictionary<Vector3,List<int>>();foreach(int f in faces)foreach(var p in Triangle(current.Positions,current.Indices,f)){budget.Take();if(!incident.TryGetValue(p,out var list))incident.Add(p,list=new List<int>());list.Add(f);}
            var pending=new HashSet<int>(faces);while(pending.Count>0){int seed=pending.Min();var queue=new Queue<int>();var component=new List<int>();queue.Enqueue(seed);pending.Remove(seed);while(queue.Count>0){int face=queue.Dequeue();budget.Take();component.Add(face);foreach(var p in Triangle(current.Positions,current.Indices,face))foreach(int neighbor in incident[p]){budget.Take();if(pending.Remove(neighbor))queue.Enqueue(neighbor);}}yield return component.ToArray();}
        }
        static Backing[] ConnectedChain(Backing start,List<Backing> walls,Options options,Budget budget)
        {
            var result=new List<Backing>{start};var frontier=new List<Backing>{start};for(int depth=0;depth<2;depth++){var next=new List<Backing>();foreach(var current in frontier)foreach(var other in walls){budget.Take();if(result.Contains(other)||!Joined(current,other,options))continue;result.Add(other);next.Add(other);}frontier=next;}return result.ToArray();
        }
        static bool Joined(Backing a,Backing b,Options options)
        {
            float det=Vector3.Dot(a.N,Vector3.Cross(b.N,a.Up));if(Math.Abs(det)<.2f)return false;var join=(Vector3.Cross(b.N,a.Up)*a.D+Vector3.Cross(a.Up,a.N)*b.D)/det;float x=Vector3.Dot(join,a.T),y=Vector3.Dot(join,b.T),r=options.MaximumVerifiedCornerOverflow;return (Math.Abs(x-a.Low)<=r||Math.Abs(x-a.High)<=r)&&(Math.Abs(y-b.Low)<=r||Math.Abs(y-b.High)<=r)&&Math.Min(a.Top,b.Top)>Math.Max(a.Bottom,b.Bottom);
        }
        static bool FamilyCover(Vector3[] triangle,Family family,List<Backing> walls,bool allowCorner,Options options,Budget budget,CancellationToken token,out bool strict,out Backing used)
        {
            strict=false;used=null;foreach(var wall in family.Chain){budget.Take();if(triangle.Any(p=>Vector3.Dot(p,wall.N)-wall.D>family.Outward+options.NumericalReserve||wall.D-Vector3.Dot(p,wall.N)>family.Inward+options.NumericalReserve))continue;if(!Cover(triangle,wall,walls,family.Limit,allowCorner,options,budget,token,out bool exact))continue;used=wall;strict=exact&&ReferenceEquals(wall,family.Backing);return true;}return false;
        }
        static bool Cover(Vector3[] triangle,Backing wall,List<Backing> walls,float limit,bool allowCorner,Options options,Budget budget,CancellationToken token,out bool strict)
        {
            budget.Take();strict=false;if(limit<wall.PlaneResidual)return false;float supportedLimit=limit-wall.PlaneResidual;strict=StructureProxyFiniteSurfaceUnion.TryCover(wall.Prepared,triangle,supportedLimit,false,token,out var strictProof);budget.Add(strictProof.Work);if(strict)return true;if(!allowCorner)return false;
            if(triangle.Any(p=>Vector3.Dot(p,wall.Up)<wall.Bottom-options.NumericalReserve||Vector3.Dot(p,wall.Up)>wall.Top+options.NumericalReserve))return false;
            bool overflow=false;
            foreach(var p in triangle){float x=Vector3.Dot(p,wall.T);if(x>=wall.Low-options.NumericalReserve&&x<=wall.High+options.NumericalReserve)continue;overflow=true;float end=x<wall.Low?wall.Low:wall.High;if(Math.Abs(x-end)>options.MaximumVerifiedCornerOverflow)return false;
                var point=wall.N*wall.D+wall.T*end;bool joined=false;
                foreach(var other in walls){budget.Take();if(ReferenceEquals(other,wall)||Math.Abs(Vector3.Dot(wall.N,other.N))>.98f)continue;float det=Vector3.Dot(wall.N,Vector3.Cross(other.N,wall.Up));if(Math.Abs(det)<.2f)continue;var join=(Vector3.Cross(other.N,wall.Up)*wall.D+Vector3.Cross(wall.Up,wall.N)*other.D)/det;float h=Vector3.Dot(join,other.T);if((join-point).magnitude<=options.MaximumVerifiedCornerOverflow&&h>=other.Low-options.NumericalReserve&&h<=other.High+options.NumericalReserve){joined=true;break;}}
                if(!joined)return false;}
            if(!overflow)return false;bool covered=StructureProxyFiniteSurfaceUnion.TryCover(wall.Prepared,triangle,supportedLimit,true,token,out var cornerProof);budget.Add(cornerProof.Work);return covered;
        }
        static IEnumerable<int[]> ShortHeightComponents(StructureProxyInput source,int[] faces,float maximumHeight,Budget budget)
        {
            var eligible=faces.Where(f=>{var p=Triangle(source.Positions,source.Indices,f);return p.Max(v=>Vector3.Dot(v,source.Up))-p.Min(v=>Vector3.Dot(v,source.Up))<=maximumHeight;}).ToArray();
            var incident=new Dictionary<Vector3,List<int>>();foreach(int f in eligible)foreach(var p in Triangle(source.Positions,source.Indices,f)){budget.Take();if(!incident.TryGetValue(p,out var list))incident.Add(p,list=new List<int>());list.Add(f);}
            var pending=new HashSet<int>(eligible);while(pending.Count>0){int seed=pending.Min();var q=new Queue<int>();var component=new List<int>();q.Enqueue(seed);pending.Remove(seed);while(q.Count>0){budget.Take();int f=q.Dequeue();component.Add(f);foreach(var p in Triangle(source.Positions,source.Indices,f))foreach(int next in incident[p]){budget.Take();if(pending.Remove(next))q.Enqueue(next);}}yield return component.OrderBy(f=>f).ToArray();}
        }
        static StructureProxyResult Assemble(StructureProxyInput source,StructureProxyResult current,Dictionary<string,HashSet<int>> claims,Dictionary<int,Family> removed,Dictionary<int,int> lookup,Budget budget,out int[] origins)
        {
            var p=new List<Vector3>();var ix=new List<int>();var patchIds=new List<string>();var origin=new List<int>();
            foreach(int face in Enumerable.Range(0,current.TriangleCount)){budget.Take();if(removed.ContainsKey(face))continue;int offset=p.Count;p.AddRange(Triangle(current.Positions,current.Indices,face));ix.AddRange(new[]{offset,offset+1,offset+2});patchIds.Add(current.TrianglePatchIds[face]);origin.Add(face);}
            var retained=new HashSet<string>(patchIds);foreach(var group in removed.GroupBy(x=>current.TrianglePatchIds[x.Key]))if(!retained.Contains(group.Key)){var backing=group.First().Value.Backing.Id;claims[backing].UnionWith(claims[group.Key]);}
            var records=new List<StructureProxyPatchReport>();var sourceIds=new List<int[]>();var ownerIds=new List<int[]>();
            foreach(var group in current.Patches.GroupBy(r=>r.Id)){budget.Take();if(!retained.Contains(group.Key))continue;var old=group.First();var src=claims[group.Key].OrderBy(x=>x).ToArray();records.Add(new StructureProxyPatchReport{Id=old.Id,GeometryKind=old.GeometryKind,Normal=old.Normal,PlaneDistance=old.PlaneDistance,SourceTriangles=src.Length,OutputTriangles=patchIds.Count(id=>id==old.Id),SourceArea=old.SourceArea});sourceIds.Add(src);ownerIds.Add(src.Select(id=>source.FaceOwners[lookup[id]]).Distinct().OrderBy(x=>x).ToArray());}
            origins=origin.ToArray();return new StructureProxyResult{Positions=p.ToArray(),Indices=ix.ToArray(),TrianglePatchIds=patchIds.ToArray(),Patches=records.ToArray(),SourceTriangles=current.SourceTriangles,OmittedTriangles=current.OmittedTriangles,FilledHoles=current.FilledHoles,BudgetExceeded=current.BudgetExceeded,PersistentEvidence=new StructureProxyPersistentReport{PatchSourceTriangleIds=sourceIds.ToArray(),PatchOwnerIds=ownerIds.ToArray(),PatchReasons=records.Select(r=>r.GeometryKind).ToArray()}};
        }
        static bool BackingKind(string kind)=>kind!=null&&(kind.StartsWith("OpaquePersistentFacade",StringComparison.Ordinal)||kind=="DiagnosticMajorFacadeScaffold");
        static bool GeneratedKind(string kind)=>kind!=null&&(kind.StartsWith("Major",StringComparison.Ordinal)||kind.StartsWith("DiagnosticMajor",StringComparison.Ordinal));
        static Vector3[] Triangle(Vector3[] p,int[] ix,int f)=>new[]{p[ix[f*3]],p[ix[f*3+1]],p[ix[f*3+2]]};
        static Bounds BoundsOf(Vector3[] p){var b=new Bounds(p[0],Vector3.zero);foreach(var v in p)b.Encapsulate(v);return b;}
        static bool InsideExpandedBounds(Vector3[] p,Bounds b,float reserve){var min=b.min-Vector3.one*reserve;var max=b.max+Vector3.one*reserve;return p.All(v=>v.x>=min.x&&v.x<=max.x&&v.y>=min.y&&v.y<=max.y&&v.z>=min.z&&v.z<=max.z);}
        static bool Protected(Bounds b,StructureProxyRegion[] regions)=>regions!=null&&regions.Any(r=>(r.ProtectBoundary||r.ProtectOpenings||r.ExcludeGeometry)&&b.Intersects(r.Bounds));
        static void Need(bool value,string message){if(!value)throw new InvalidOperationException(message);}
        static void Validate(Options o){foreach(float v in new[]{o.MaximumStripOutwardReach,o.MaximumStripInwardReach,o.MinimumStripAspect,o.MaximumStripMinorHeightFraction,o.MaximumStripReachMinorRatio,o.MaximumThinNormalFraction,o.MaximumThinOutwardFraction,o.MaximumThinSpanHeightFraction,o.MaximumVerifiedCornerOverflow,o.SourceBoundsReserve,o.NumericalReserve,o.MaximumBackingPlaneResidual})Need(!float.IsNaN(v)&&!float.IsInfinity(v)&&v>=0,"Invalid ornament policy.");Need(o.MinimumStripAspect>=3&&o.MaximumStripOutwardReach<=1.5f&&o.MaximumStripInwardReach<=2&&o.MaximumVerifiedCornerOverflow<=.35f&&o.MaximumBackingPlaneResidual<=.025f&&o.MaximumOwnerTriangles>0,"Ornament policy exceeds diagnostic limits.");}
    }
}
