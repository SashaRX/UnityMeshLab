using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Detached, explicit replacement proof for intact repeated facade modules inside a
    /// coarse preservation region. Retirement, new source geometry and intentional opening fill
    /// are different claims. This factory never changes a mesh or exempts a region/owner wholesale.</summary>
    internal static partial class StructureProxyFacadeInstanceReplacement
    {
        internal const int Revision=2;
        static readonly object Seal=new object();
        internal sealed class Options
        {
            public bool Enabled,AllowProtectedFacadeReplacement,AllowOpaqueOpeningFill,AllowDistributedSourceGround;
            public double MaximumLegacyProfileDeviation=.75,MaximumNewSourceProfileDeviation=.055;
            public double MaximumFilledAreaFraction=.05,MaximumPreservedOpeningAdjustmentFraction=.0005,NumericalReserve=1e-5;
            public int MaximumWork=500000000;
        }
        [Serializable] internal sealed class ContactDecision { public int OwnerId,IdentityWitnesses; public bool Passed,WholeFootprintPassed,FiniteSweepPassed; public string WholeFootprintReason,LastIdentityReason,ProofKind; public double UncoveredProjectedArea,MaximumSourceNormalReach; }
        [Serializable] internal sealed class Report
        {
            public bool Passed,OpaqueOpeningFill,GroundExtended;
            public string Reason,OpeningPolicy;
            public long Work;
            public int RetiredTriangles,NewTriangles,ProtectedRemovedTriangles,ProtectedNewTriangles,ContextRepeatedOwners,RetainedExistingContacts,PreservedOpenings;
            public double SourceOpeningWidth,SourceOpeningHeight,ConservativeOpeningAddedArea,MaximumOpeningEnvelopeDeviation;
            public double MaximumLegacyDistance,MaximumLegacyNormalDistance,MaximumNewSourceDistance,FilledProjectedArea,FilledAreaFraction,MinimumUnclassifiedSourceSeparation;
            public GroundEvidence Ground;
            public ContactDecision[] Contacts=Array.Empty<ContactDecision>();
            public string Scope="Explicit intact repeated-source facade replacement. Legacy edge error is separate from the unchanged normal limit. New geometry is source-derived; opaque opening fill, when enabled, is measured policy geometry, not raw surface equivalence. All other current geometry and attachment/interface coordinates must remain exact. Distributed ground extension requires separate exact base-source witnesses and reports every non-door source support gap.";
        }
        internal sealed class RetainedContact
        {
            public int SourceOwnerId {get;} public IReadOnlyList<int> SourceTriangleIds {get;} public IReadOnlyList<int> CurrentTriangleIds {get;} public IReadOnlyList<string> CurrentTriangleHashes {get;}
            public double MaximumSourceNormalReach {get;} public double MaximumWallNormalDisplacement {get;} public double MaximumWallProfileDisplacement {get;} public double UncoveredProjectedArea {get;}
            public string CoverageMode {get;} public IReadOnlyList<int> ContactSourceTriangleIds {get;} public IReadOnlyList<IReadOnlyList<Vector3>> ContactFragments {get;}
            public string Scope=>CoverageMode=="WholeSourceFootprint"?"Unchanged existing contact only: every full source facet already projects onto the legacy opaque wall. Not identity, ancestry, removal, transfer or new-face authority.":"Unchanged finite contact only: every source facet was partitioned against the conservative old/new finite wall displacement sweep. All intersecting polygons, segments and points are covered by the old finite union. Remote neighbor geometry receives no identity, ancestry, removal, transfer or new-face authority.";
            internal RetainedContact(object seal,int owner,int[] sourceIds,int[] currentFaces,StructureProxyResult current,double reach,double displacement,double uncovered,double profileDisplacement=0,string mode="WholeSourceFootprint",int[] contactIds=null,Vector3[][] fragments=null)
            {Need(ReferenceEquals(seal,Seal),"Only the replacement factory can issue an unchanged-contact proof.");SourceOwnerId=owner;SourceTriangleIds=Array.AsReadOnly((int[])sourceIds.Clone());CurrentTriangleIds=Array.AsReadOnly((int[])currentFaces.Clone());CurrentTriangleHashes=Array.AsReadOnly(currentFaces.Select(f=>TriangleHash(current,f)).ToArray());MaximumSourceNormalReach=reach;MaximumWallNormalDisplacement=displacement;MaximumWallProfileDisplacement=profileDisplacement;UncoveredProjectedArea=uncovered;CoverageMode=mode;ContactSourceTriangleIds=Array.AsReadOnly((int[])(contactIds??Array.Empty<int>()).Clone());ContactFragments=Array.AsReadOnly((fragments??Array.Empty<Vector3[]>()).Select(f=>(IReadOnlyList<Vector3>)Array.AsReadOnly((Vector3[])f.Clone())).ToArray());}
        }
        internal sealed class Certificate
        {
            public StructureProxyFacadeInstanceTemplates.Domain Domain {get;}
            public string SourceInputFingerprint {get;} public string InputGeometryFingerprint {get;} public string InputSupportFingerprint {get;} public string PolicyFingerprint {get;} public string ProposedGeometryFingerprint {get;}
            public IReadOnlyList<int> CurrentTriangleIds {get;} public IReadOnlyList<string> CurrentTriangleHashes {get;} public IReadOnlyList<string> OriginalPatchIds {get;} public IReadOnlyList<int> OriginalSourceClaims {get;} public IReadOnlyList<int> SourceTriangleIds {get;}
            public IReadOnlyList<Vector3> Positions {get;} public IReadOnlyList<int> Indices {get;}
            public IReadOnlyList<int> ProtectedRemovedTriangleIds {get;} public IReadOnlyList<int> ProtectedNewTriangleIds {get;}
            public IReadOnlyList<StructureProxyRepeatedSourceEvidence.Certificate> ContextIdentityCertificates {get;} public IReadOnlyList<RetainedContact> RetainedContacts {get;}
            public double MaximumLegacyDistance {get;} public double MaximumLegacyNormalDistance {get;} public double MaximumNewSourceDistance {get;}
            public double DeclaredLegacyProfileDeviation {get;} public double DeclaredNormalDeviation {get;} public double FilledProjectedArea {get;} public double FilledAreaFraction {get;} public double MinimumUnclassifiedSourceSeparation {get;}
            public int PreservedOpenings {get;} public double SourceOpeningWidth {get;} public double SourceOpeningHeight {get;} public double ConservativeOpeningAddedArea {get;} public double MaximumOpeningEnvelopeDeviation {get;}
            public string OpeningPolicy {get;} public bool OpaqueOpeningFill {get;} public bool SourceEquivalent=>false; public bool GroundExtended=>Ground!=null; public GroundEvidence Ground {get;}
            internal Certificate(object seal,StructureProxyFacadeInstanceTemplates.Domain domain,StructureProxyResult current,StructureProxySettings policy,Options options,int[] faces,int[] claims,Vector3[] positions,int[] indices,List<StructureProxyRepeatedSourceEvidence.Certificate> context,List<RetainedContact> contacts,Report report)
            {
                Need(ReferenceEquals(seal,Seal),"Only the validated replacement factory can construct a certificate.");Domain=domain;SourceInputFingerprint=domain.Identity.InputFingerprint;InputGeometryFingerprint=GeometryHash(current.Positions,current.Indices);InputSupportFingerprint=SupportHash(current);PolicyFingerprint=PolicyHash(policy);ProposedGeometryFingerprint=GeometryHash(positions,indices);
                CurrentTriangleIds=Array.AsReadOnly((int[])faces.Clone());CurrentTriangleHashes=Array.AsReadOnly(faces.Select(f=>TriangleHash(current,f)).ToArray());OriginalPatchIds=Array.AsReadOnly(faces.Select(f=>current.TrianglePatchIds[f]).Distinct().OrderBy(s=>s,StringComparer.Ordinal).ToArray());OriginalSourceClaims=Array.AsReadOnly((int[])claims.Clone());SourceTriangleIds=Array.AsReadOnly(domain.SourceTriangleIds.Concat(claims).Concat(report.Ground?.SourceTriangleIds??Array.Empty<int>()).Distinct().OrderBy(i=>i).ToArray());Positions=Array.AsReadOnly((Vector3[])positions.Clone());Indices=Array.AsReadOnly((int[])indices.Clone());ContextIdentityCertificates=Array.AsReadOnly(context.ToArray());Ground=report.Ground;RetainedContacts=Array.AsReadOnly(contacts.ToArray());
                ProtectedRemovedTriangleIds=Array.AsReadOnly(faces.Where(f=>Protected(Tri(current.Positions,current.Indices,f),policy,false)).ToArray());ProtectedNewTriangleIds=Array.AsReadOnly(Enumerable.Range(0,indices.Length/3).Where(f=>Protected(Tri(positions,indices,f),policy,false)).ToArray());MaximumLegacyDistance=report.MaximumLegacyDistance;MaximumLegacyNormalDistance=report.MaximumLegacyNormalDistance;MaximumNewSourceDistance=report.MaximumNewSourceDistance;DeclaredLegacyProfileDeviation=options.MaximumLegacyProfileDeviation;DeclaredNormalDeviation=domain.MaximumNormalRelief;FilledProjectedArea=report.FilledProjectedArea;FilledAreaFraction=report.FilledAreaFraction;MinimumUnclassifiedSourceSeparation=report.MinimumUnclassifiedSourceSeparation;OpaqueOpeningFill=report.OpaqueOpeningFill;OpeningPolicy=report.OpeningPolicy;PreservedOpenings=report.PreservedOpenings;SourceOpeningWidth=report.SourceOpeningWidth;SourceOpeningHeight=report.SourceOpeningHeight;ConservativeOpeningAddedArea=report.ConservativeOpeningAddedArea;MaximumOpeningEnvelopeDeviation=report.MaximumOpeningEnvelopeDeviation;
            }
        }
        sealed class Budget {internal long Used;readonly int maximum;readonly CancellationToken token;internal Budget(int max,CancellationToken t){maximum=max;token=t;}internal int Remaining=>(int)Math.Max(0,maximum-Used);internal void Take(long n=1){token.ThrowIfCancellationRequested();Need(n>=0&&Used<=maximum-n,"Replacement proof work budget exhausted.");Used+=n;}}
        internal static bool TryCertify(StructureProxyInput source,StructureProxyResult current,StructureProxySettings policy,StructureProxyFacadeInstanceTemplates.Domain domain,Options options,CancellationToken token,out Certificate certificate,out Report report)
        {
            certificate=null;report=new Report();Budget work=null;var contactDecisions=new List<ContactDecision>();
            try
            {
                Need(options!=null&&options.Enabled&&options.AllowProtectedFacadeReplacement,"Explicit protected facade replacement opt-in required.");Need(options.MaximumWork>0&&Finite(options.MaximumLegacyProfileDeviation)&&options.MaximumLegacyProfileDeviation>0&&options.MaximumLegacyProfileDeviation<=.75&&Finite(options.MaximumNewSourceProfileDeviation)&&options.MaximumNewSourceProfileDeviation>=0&&options.MaximumNewSourceProfileDeviation<=.055&&Finite(options.MaximumFilledAreaFraction)&&options.MaximumFilledAreaFraction>=0&&options.MaximumFilledAreaFraction<=.05&&Finite(options.MaximumPreservedOpeningAdjustmentFraction)&&options.MaximumPreservedOpeningAdjustmentFraction>=0&&options.MaximumPreservedOpeningAdjustmentFraction<=.0005&&options.NumericalReserve>0&&options.NumericalReserve<=1e-5,"Invalid separate replacement proof budgets.");
                Need(source?.Positions!=null&&source.Indices!=null&&source.SourceTriangleIds!=null&&source.FaceOwners!=null&&source.Owners!=null&&current?.Positions!=null&&current.Indices!=null&&current.Patches!=null&&current.TrianglePatchIds?.Length==current.TriangleCount&&current.PersistentEvidence?.PatchSourceTriangleIds?.Length==current.Patches.Length&&current.PersistentEvidence.PatchOwnerIds?.Length==current.Patches.Length&&domain!=null&&policy!=null,"Complete source/current/protection evidence required.");
                work=new Budget(options.MaximumWork,token);work.Take();Need(domain.IntersectsProtection,"This explicit replacement route is only for protected intact source modules.");bool inputBound=StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(source,domain.Identity,work.Remaining,token,out var binding);work.Take(binding.Work);Need(inputBound,binding.Reason);
                var lookup=source.SourceTriangleIds.Select((id,f)=>(id,f)).ToDictionary(x=>x.id,x=>x.f);var module=new HashSet<int>(domain.SourceTriangleIds);var patches=current.Patches.Select((p,i)=>(p,i)).ToDictionary(x=>x.p.Id,x=>x.i,StringComparer.Ordinal);
                Need(current.Indices.All(i=>i>=0&&i<current.Positions.Length)&&current.TrianglePatchIds.All(patches.ContainsKey),"Invalid current geometry or patch mapping.");
                var selectedPatches=Enumerable.Range(0,current.Patches.Length).Where(p=>current.PersistentEvidence.PatchSourceTriangleIds[p].Any(module.Contains)&&current.Patches[p].GeometryKind!=null&&current.Patches[p].GeometryKind.StartsWith("OpaquePersistentFacade",StringComparison.Ordinal)).ToArray();Need(selectedPatches.Length>0,"No complete legacy opaque module remains to replace.");
                var selectedIds=new HashSet<string>(selectedPatches.Select(p=>current.Patches[p].Id));var faces=Enumerable.Range(0,current.TriangleCount).Where(f=>selectedIds.Contains(current.TrianglePatchIds[f])).ToArray();Need(faces.Length>0,"Legacy module has no current geometry.");var claims=selectedPatches.SelectMany(p=>current.PersistentEvidence.PatchSourceTriangleIds[p]).Distinct().OrderBy(i=>i).ToArray();Need(claims.All(lookup.ContainsKey),"Unknown legacy source claims.");
                foreach(int p in selectedPatches){work.Take();Need(current.PersistentEvidence.PatchSourceTriangleIds[p].Select(id=>source.FaceOwners[lookup[id]]).Distinct().OrderBy(i=>i).SequenceEqual(current.PersistentEvidence.PatchOwnerIds[p].Distinct().OrderBy(i=>i)),"Legacy source and owner claims disagree.");}
                Need(!domain.Identity.ReferenceSourceTriangleIds.Any(id=>Protected(Tri(source.Positions,source.Indices,lookup[id]),policy,false)),"Repeated reference must be outside preservation and exclusion regions.");
                var cover=Prepare(domain.CoveragePositions,domain.CoverageIndices,options,work,token);Need(cover.Convex,"Factory source envelope is not certified convex.");var rectangle=BodyRectangle(domain,source.Up,options,work,token,cover,out double sourceError);var output=rectangle;var outputIndices=new[]{0,1,2,0,2,3};report.MaximumNewSourceDistance=sourceError;
                if(!options.AllowOpaqueOpeningFill)PreserveSourceDoorway(source,current,faces,domain,rectangle,options,work,report,out output,out outputIndices);
                Need(!Protected(output,policy,true)&&!faces.Any(f=>Protected(Tri(current.Positions,current.Indices,f),policy,true)),"Explicit exclusion is never overridden.");
                var projected=new List<Vector3>();var normal=domain.Normal;double plane=domain.PlaneDistance;
                foreach(int face in faces)
                {
                    work.Take();var tri=Tri(current.Positions,current.Indices,face);double distance=tri.Max(p=>Math.Abs(Dot(normal,p)-plane));report.MaximumLegacyNormalDistance=Math.Max(report.MaximumLegacyNormalDistance,distance);Need(distance<=domain.MaximumNormalRelief,"Legacy normal displacement exceeds the unchanged source-template normal limit.");Need(Cover(cover,tri,options.MaximumLegacyProfileDeviation,true,work,token,out var proof),"Incomplete legacy module: a whole current triangle exceeds the finite legacy profile budget.");report.MaximumLegacyDistance=Math.Max(report.MaximumLegacyDistance,proof.MaximumDistanceBound);projected.AddRange(tri.Select(p=>Project(p,normal,plane)));
                }
                var legacy=Prepare(projected.ToArray(),Enumerable.Range(0,projected.Count).ToArray(),options,work,token);double area=0;for(int f=0;f<outputIndices.Length/3;f++){var tri=Tri(output,outputIndices,f);Cover(legacy,tri,domain.MaximumNormalRelief,false,work,token,out var opening);Need(Finite(opening.UncoveredProjectedArea),"Unreliable projected opening measurement.");report.FilledProjectedArea+=opening.UncoveredProjectedArea;area+=Area(tri);}report.FilledAreaFraction=report.FilledProjectedArea/area;report.OpaqueOpeningFill=options.AllowOpaqueOpeningFill&&report.FilledProjectedArea>options.NumericalReserve*options.NumericalReserve;report.OpeningPolicy=options.AllowOpaqueOpeningFill?"ExplicitOpaqueOpeningFill":"PreserveRawSourceGroundConnectedOpening";
                // The source-defined doorway remains open by default. Numerical/legacy edge
                // slivers may differ under the separately measured legacy profile, but not a
                // material aperture. A source doorway cannot borrow this small area reserve.
                Need(options.AllowOpaqueOpeningFill||report.FilledAreaFraction<=options.MaximumPreservedOpeningAdjustmentFraction,"Opaque opening fill requires its separate explicit opt-in.");Need(report.FilledAreaFraction<=options.MaximumFilledAreaFraction,"Missing legacy opening area exceeds the explicit opaque opening fraction.");
                // Existing donor associations are not ownership authority. Every non-module claim
                // must be a finite shallow face of an independently exact repeated source owner.
                foreach(int id in claims.Where(id=>!module.Contains(id)))
                {
                    work.Take();var tri=Tri(source.Positions,source.Indices,lookup[id]);Need(tri.All(p=>Math.Abs(Dot(normal,p)-plane)<=domain.MaximumNormalRelief),"A non-module source donor exceeds the unchanged normal limit.");Need(Cover(cover,tri,options.MaximumLegacyProfileDeviation,true,work,token,out _),"A non-module source donor is outside the finite legacy module domain.");
                }
                if(options.AllowDistributedSourceGround)
                {
                    report.Ground=ExtendCertifiedSourceGround(source,policy,domain,output,outputIndices,options,work,token,out var extended);output=extended;report.GroundExtended=true;
                    Need(!Protected(output,policy,true),"Ground extension intersects explicit exclusion.");
                }
                var byOwner=Enumerable.Range(0,source.FaceOwners.Length).GroupBy(f=>source.FaceOwners[f]).ToDictionary(g=>g.Key,g=>g.ToArray());var bounds=byOwner.ToDictionary(g=>g.Key,g=>BoundsOf(g.Value.SelectMany(f=>Tri(source.Positions,source.Indices,f)).ToArray()));work.Take(source.FaceOwners.Length);
                var nearOwners=new HashSet<int>(claims.Where(id=>!module.Contains(id)).Select(id=>source.FaceOwners[lookup[id]]));var proposalBounds=BoundsOf(output);double minimum=double.PositiveInfinity;
                foreach(var pair in byOwner)
                {
                    work.Take();if(pair.Key==domain.SourceOwnerId)continue;double gap=BoundsDistance(proposalBounds,bounds[pair.Key]);if(gap>domain.MaximumNormalRelief+options.NumericalReserve){minimum=Math.Min(minimum,gap);continue;}bool near=false;double nearest=double.PositiveInfinity;
                    foreach(int face in pair.Value){work.Take();gap=BoundsDistance(proposalBounds,BoundsOf(Tri(source.Positions,source.Indices,face)));nearest=Math.Min(nearest,gap);if(gap<=domain.MaximumNormalRelief+options.NumericalReserve)near=true;}
                    if(near)nearOwners.Add(pair.Key);else minimum=Math.Min(minimum,nearest);
                }
                var context=new List<StructureProxyRepeatedSourceEvidence.Certificate>();var contacts=new List<RetainedContact>();var donorOwners=new HashSet<int>(claims.Where(id=>!module.Contains(id)).Select(id=>source.FaceOwners[lookup[id]]));
                foreach(int owner in nearOwners.OrderBy(i=>i))
                {
                    work.Take();var contactDecision=new ContactDecision{OwnerId=owner};contactDecisions.Add(contactDecision);Need(owner>=0&&owner<source.Owners.Length,"Unknown source contact owner.");var o=source.Owners[owner];bool certified=false;
                    // A non-removable small contact need not satisfy a transferable-template
                    // precision gate. Its FULL source footprint must already have opaque backing;
                    // no newly filled projected region can acquire this contact by this proof.
                    if(!donorOwners.Contains(owner))
                    {
                        bool existing=true;double reach=0,uncovered=0;
                        foreach(int face in byOwner[owner]){work.Take();bool covered=Cover(legacy,Tri(source.Positions,source.Indices,face),options.MaximumLegacyProfileDeviation,false,work,token,out var cp);reach=Math.Max(reach,cp.MaximumNormalOffset);uncovered+=cp.UncoveredProjectedArea;if(!covered){contactDecision.WholeFootprintReason=cp.Reason;existing=false;break;}}
                        contactDecision.WholeFootprintPassed=existing;contactDecision.UncoveredProjectedArea=uncovered;contactDecision.MaximumSourceNormalReach=reach;Vector3[][] contactFragments=null;int[] contactSourceIds=null;string contactMode="WholeSourceFootprint";
                        if(!existing)
                        {
                            existing=TryCoverFiniteContactSweep(source,byOwner[owner],output,outputIndices,projected.ToArray(),normal,plane,report.MaximumLegacyNormalDistance,legacy,options,work,token,out contactFragments,out contactSourceIds,out reach,out uncovered);contactMode="FiniteWallContactSweep";contactDecision.FiniteSweepPassed=existing;
                        }
                        if(existing)
                        {
                            var ownerIds=new HashSet<int>(byOwner[owner].Select(f=>source.SourceTriangleIds[f]));var contextPatches=new HashSet<string>(Enumerable.Range(0,current.Patches.Length).Where(pi=>current.PersistentEvidence.PatchSourceTriangleIds[pi].Any(ownerIds.Contains)).Select(pi=>current.Patches[pi].Id));var contextFaces=Enumerable.Range(0,current.TriangleCount).Where(f=>contextPatches.Contains(current.TrianglePatchIds[f])).ToArray();Need(!contextFaces.Intersect(faces).Any(),"A retained existing contact cannot overlap the retired current module.");contactDecision.Passed=true;contactDecision.ProofKind=contactMode;contacts.Add(new RetainedContact(Seal,owner,ownerIds.OrderBy(id=>id).ToArray(),contextFaces,current,reach,report.MaximumLegacyNormalDistance,uncovered,report.MaximumLegacyDistance,contactMode,contactSourceIds,contactFragments));continue;
                        }
                    }
                    foreach(int witness in byOwner.Keys.Where(w=>w!=owner&&w>=0&&w<source.Owners.Length&&source.Owners[w].SourceMeshId==o.SourceMeshId&&source.Owners[w].GeometrySignature==o.GeometrySignature&&!Protected(bounds[w],policy,false)).OrderBy(w=>w))
                    {
                        work.Take();bool ok=StructureProxyRepeatedSourceEvidence.TryCertify(source,owner,witness,work.Remaining,token,out var evidence,out var proof);work.Take(proof.Work);contactDecision.IdentityWitnesses++;contactDecision.LastIdentityReason=proof.Reason;if(!ok)continue;context.Add(evidence);certified=true;contactDecision.Passed=true;contactDecision.ProofKind="ExactRepeatedSourceContext";break;
                    }
                    if(!certified)contactDecision.ProofKind="UnclassifiedOrAmbiguousContact";
                }
                Need(contactDecisions.All(d=>d.Passed),"Unclassified or ambiguous source contacts: "+string.Join(",",contactDecisions.Where(d=>!d.Passed).Select(d=>d.OwnerId))+"; all contacts were evaluated without granting authority.");
                report.MinimumUnclassifiedSourceSeparation=minimum;report.ContextRepeatedOwners=context.Count;report.RetainedExistingContacts=contacts.Count;report.RetiredTriangles=faces.Length;report.NewTriangles=outputIndices.Length/3;report.ProtectedRemovedTriangles=faces.Count(f=>Protected(Tri(current.Positions,current.Indices,f),policy,false));report.ProtectedNewTriangles=Enumerable.Range(0,outputIndices.Length/3).Count(f=>Protected(Tri(output,outputIndices,f),policy,false));
                certificate=new Certificate(Seal,domain,current,policy,options,faces,claims,output,outputIndices,context,contacts,report);report.Passed=true;report.Reason="Separate complete legacy retirement and source-derived new-face proofs passed; other geometry and context contacts must remain exact.";return true;
            }
            catch(InvalidOperationException error){report.Reason=error.Message;return false;}
            finally{report.Work=work?.Used??0;report.Contacts=contactDecisions.ToArray();}
        }
        internal static bool ValidateBinding(StructureProxyInput source,StructureProxyResult current,StructureProxySettings policy,Certificate certificate,int maximumWork,CancellationToken token,out Report report)
        {
            report=new Report();try{Need(certificate!=null&&current!=null&&policy!=null,"Missing replacement certificate/input.");token.ThrowIfCancellationRequested();Need(GeometryHash(current.Positions,current.Indices)==certificate.InputGeometryFingerprint&&SupportHash(current)==certificate.InputSupportFingerprint&&PolicyHash(policy)==certificate.PolicyFingerprint,"Replacement current geometry, support or policy binding is stale.");bool ok=StructureProxyRepeatedSourceEvidence.TryValidateInputBinding(source,certificate.Domain.Identity,maximumWork,token,out var binding);report.Work=binding.Work;Need(ok,binding.Reason);report.Passed=true;report.Reason="Immutable replacement source/current/policy binding verified.";return true;}catch(InvalidOperationException e){report.Reason=e.Message;return false;}
        }
        static Vector3[] BodyRectangle(StructureProxyFacadeInstanceTemplates.Domain domain,Vector3 capturedUp,Options options,Budget work,CancellationToken token,StructureProxyFiniteSurfaceUnion.Prepared cover,out double error)
        {
            var n=domain.Normal;var up=(capturedUp-n*Vector3.Dot(capturedUp,n)).normalized;var tangent=Vector3.Cross(up,n).normalized;var p=domain.Positions;double low=p.Min(v=>Dot(tangent,v)),high=p.Max(v=>Dot(tangent,v)),middle=(p.Min(v=>Dot(up,v))+p.Max(v=>Dot(up,v)))*.5;double bottom=p.Where(v=>Dot(up,v)<middle).Max(v=>Dot(up,v)),top=p.Where(v=>Dot(up,v)>middle).Min(v=>Dot(up,v));Need(top>bottom&&high>low,"No regular source-derived body rectangle.");
            Vector3 At(double x,double y)=>new Vector3((float)(n.x*domain.PlaneDistance+tangent.x*x+up.x*y),(float)(n.y*domain.PlaneDistance+tangent.y*x+up.y*y),(float)(n.z*domain.PlaneDistance+tangent.z*x+up.z*y));var result=new[]{At(low,bottom),At(high,bottom),At(high,top),At(low,top)};if(Vector3.Dot(Vector3.Cross(result[1]-result[0],result[2]-result[0]),n)<0)Array.Reverse(result);
            Need(Cover(cover,result,options.NumericalReserve,true,work,token,out var forward),"Source-derived regular body does not fit the source envelope within numerical representation uncertainty.");var rect=Prepare(result,new[]{0,1,2,0,2,3},options,work,token);Need(Cover(rect,domain.CoveragePositions,options.MaximumNewSourceProfileDeviation,true,work,token,out var reverse),"Source outline differs materially from a regular body rectangle.");error=Math.Max(forward.MaximumDistanceBound,reverse.MaximumDistanceBound);return result;
        }
        // Trace the raw source's ground-connected aperture, retaining its arch rather than
        // replacing it with a bounding rectangle. Side regions terminate at the source crown;
        // their triangulation never fans across the full building-height body above it.
        static void PreserveSourceDoorway(StructureProxyInput source,StructureProxyResult current,int[] legacyFaces,StructureProxyFacadeInstanceTemplates.Domain domain,Vector3[] rectangle,Options options,Budget work,Report report,out Vector3[] positions,out int[] indices)
        {
            positions=rectangle;indices=new[]{0,1,2,0,2,3};var n=domain.Normal;var up=(source.Up-n*Vector3.Dot(source.Up,n)).normalized;var tangent=Vector3.Cross(up,n).normalized;
            double low=rectangle.Min(v=>Dot(tangent,v)),high=rectangle.Max(v=>Dot(tangent,v)),bottom=rectangle.Min(v=>Dot(up,v)),top=rectangle.Max(v=>Dot(up,v));var triangles=new List<double[][]>();var legacyTriangles=new List<double[][]>();var levels=new List<double>{bottom,top};
            foreach(int face in domain.Identity.SourceInputTriangleIndices){work.Take();var raw=Tri(source.Positions,source.Indices,face);var tri=raw.Select(v=>new[]{Dot(tangent,v),Dot(up,v)}).ToArray();double a=(tri[1][0]-tri[0][0])*(tri[2][1]-tri[0][1])-(tri[1][1]-tri[0][1])*(tri[2][0]-tri[0][0]);if(Math.Abs(a)<=1e-9)continue;triangles.Add(tri);levels.AddRange(tri.Select(v=>v[1]).Where(y=>y>bottom+1e-5&&y<top-1e-5));}
            foreach(int face in legacyFaces){work.Take();var tri=Tri(current.Positions,current.Indices,face).Select(v=>new[]{Dot(tangent,v),Dot(up,v)}).ToArray();legacyTriangles.Add(tri);levels.AddRange(tri.Select(v=>v[1]).Where(y=>y>bottom+1e-5&&y<top-1e-5));}
            var stations=levels.OrderBy(y=>y).Aggregate(new List<double>(),(list,y)=>{if(list.Count==0||y-list[list.Count-1]>1e-5)list.Add(y);return list;});double minimumWidth=Math.Max(1,(high-low)*.05),minimumHeight=Math.Max(1,(top-bottom)*.08);var left=new List<double[]>();var right=new List<double[]>();double openingTop=bottom,center=0,sourceOpeningArea=0;
            for(int station=0;station<stations.Count-1;station++)
            {
                work.Take();double y=(stations[station]+stations[station+1])*.5;
                List<double[]> Gaps(List<double[][]> input)
                {
                    var spans=new List<double[]>();foreach(var tri in input){work.Take();var hits=new List<double[]>();for(int e=0;e<3;e++){var a=tri[e];var b=tri[(e+1)%3];if((a[1]<=y&&b[1]>y)||(b[1]<=y&&a[1]>y)){double slope=(b[0]-a[0])/(b[1]-a[1]);hits.Add(new[]{a[0]+slope*(y-a[1]),slope});}}if(hits.Count>=2){var lo=hits.OrderBy(v=>v[0]).First();var hi=hits.OrderByDescending(v=>v[0]).First();spans.Add(new[]{lo[0],hi[0],lo[1],hi[1]});}}
                    var merged=new List<double[]>();foreach(var span in spans.OrderBy(a=>a[0])){if(merged.Count==0||span[0]>merged[merged.Count-1][1]+options.NumericalReserve)merged.Add((double[])span.Clone());else if(span[1]>merged[merged.Count-1][1]){merged[merged.Count-1][1]=span[1];merged[merged.Count-1][3]=span[3];}}
                    var gaps=new List<double[]>();for(int i=1;i<merged.Count;i++){var a=merged[i-1];var b=merged[i];if(b[0]-a[1]>options.NumericalReserve&&a[1]>low+options.NumericalReserve&&b[0]<high-options.NumericalReserve)gaps.Add(new[]{a[1],b[0],a[3],b[2]});}return gaps;
                }
                var gaps=Gaps(triangles);var oldGaps=Gaps(legacyTriangles);double[] sourceGap=null;
                if(station==0){var starts=gaps.Where(g=>g[1]-g[0]>=minimumWidth).ToArray();if(starts.Length==0)return;Need(starts.Length==1,"Multiple ground-connected source openings need a joint opening template.");sourceGap=starts[0];center=(sourceGap[0]+sourceGap[1])*.5;}else{var matching=gaps.Where(g=>g[0]<=center&&g[1]>=center).ToArray();Need(matching.Length<=1,"Source opening branches require a richer opening template.");if(matching.Length==1)sourceGap=matching[0];}
                var oldMatching=oldGaps.Where(g=>g[0]<=center&&g[1]>=center).ToArray();Need(oldMatching.Length<=1,"Legacy doorway branches require a joint opening template.");var legacyGap=oldMatching.Length==1?oldMatching[0]:null;
                if(sourceGap==null&&legacyGap==null){openingTop=stations[station];break;}
                // The lower envelope of left boundaries and upper envelope of right boundaries
                // preserve BOTH openings. A chord between endpoint envelopes is conservative
                // even when the two affine boundaries cross within this station band.
                double loY=stations[station],hiY=stations[station+1];double Left(double[] g,double yy)=>g==null?double.PositiveInfinity:g[0]+g[2]*(yy-y);double Right(double[] g,double yy)=>g==null?double.NegativeInfinity:g[1]+g[3]*(yy-y);
                double l0=Math.Min(Left(sourceGap,loY),Left(legacyGap,loY)),l1=Math.Min(Left(sourceGap,hiY),Left(legacyGap,hiY)),r0=Math.Max(Right(sourceGap,loY),Right(legacyGap,loY)),r1=Math.Max(Right(sourceGap,hiY),Right(legacyGap,hiY));
                if(sourceGap!=null){sourceOpeningArea+=(sourceGap[1]-sourceGap[0])*(hiY-loY);report.MaximumOpeningEnvelopeDeviation=Math.Max(report.MaximumOpeningEnvelopeDeviation,Math.Max(Math.Max(Math.Abs(l0-Left(sourceGap,loY)),Math.Abs(l1-Left(sourceGap,hiY))),Math.Max(Math.Abs(r0-Right(sourceGap,loY)),Math.Abs(r1-Right(sourceGap,hiY)))));}
                else report.MaximumOpeningEnvelopeDeviation=Math.Max(report.MaximumOpeningEnvelopeDeviation,hiY-left[left.Count-1][1]);
                Need(report.MaximumOpeningEnvelopeDeviation<=options.MaximumLegacyProfileDeviation,"Conservative doorway envelope exceeds the separate legacy profile bound.");var gap=new[]{(l0+l1)*.5,(r0+r1)*.5,(l1-l0)/(hiY-loY),(r1-r0)/(hiY-loY)};
                double y0=stations[station],y1=stations[station+1];if(left.Count==0){left.Add(new[]{gap[0]+gap[2]*(y0-y),y0});right.Add(new[]{gap[1]+gap[3]*(y0-y),y0});}left.Add(new[]{gap[0]+gap[2]*(y1-y),y1});right.Add(new[]{gap[1]+gap[3]*(y1-y),y1});openingTop=y1;
            }
            Need(left.Count>=2&&openingTop-bottom>=minimumHeight&&openingTop<top-options.NumericalReserve,"Ground-connected source gap is not a bounded architectural doorway.");
            double openingArea=0;for(int i=1;i<left.Count;i++)openingArea+=((right[i-1][0]-left[i-1][0])+(right[i][0]-left[i][0]))*.5*(left[i][1]-left[i-1][1]);report.ConservativeOpeningAddedArea=Math.Max(0,openingArea-sourceOpeningArea);SimplifyCollinear(left,options.NumericalReserve);SimplifyCollinear(right,options.NumericalReserve);Need(left.All(v=>v[0]>low&&v[0]<high)&&right.All(v=>v[0]>low&&v[0]<high),"Source opening reaches an outer body side.");
            Vector3 At(double x,double y)=>new Vector3((float)(n.x*domain.PlaneDistance+tangent.x*x+up.x*y),(float)(n.y*domain.PlaneDistance+tangent.y*x+up.y*y),(float)(n.z*domain.PlaneDistance+tangent.z*x+up.z*y));var output=new List<Vector3>();var outputIndices=new List<int>();
            void Polygon(List<double[]> points){var q=points.Select(v=>At(v[0],v[1])).ToArray();if(Vector3.Dot(Vector3.Cross(q[1]-q[0],q[2]-q[0]),n)<0)Array.Reverse(q);int offset=output.Count;output.AddRange(q);for(int i=1;i<q.Length-1;i++){Need(Vector3.Dot(Vector3.Cross(q[i]-q[0],q[i+1]-q[0]),n)>0,"Opening side visibility is not a valid source-preserving fan.");outputIndices.AddRange(new[]{offset,offset+i,offset+i+1});}}
            // Anchor each side at its OUTER crown corner, not a ground corner across the whole wall.
            var l=new List<double[]>{new[]{low,openingTop},new[]{low,bottom}};l.AddRange(left);Polygon(l);var r=new List<double[]>{new[]{high,openingTop}};r.AddRange(right.AsEnumerable().Reverse());r.Add(new[]{high,bottom});Polygon(r);
            double crownLeft=left[left.Count-1][0],crownRight=right[right.Count-1][0];var upper=new List<double[]>{new[]{low,top},new[]{low,openingTop},new[]{crownLeft,openingTop}};if(crownRight-crownLeft>options.NumericalReserve)upper.Add(new[]{crownRight,openingTop});upper.Add(new[]{high,openingTop});upper.Add(new[]{high,top});
            // Collinear base stations are shared exactly with the two side regions. A fan from
            // the upper-left corner gives positive-area triangles without a T-junction.
            Polygon(upper);positions=output.ToArray();indices=outputIndices.ToArray();report.PreservedOpenings=1;report.SourceOpeningWidth=right.Max(v=>v[0])-left.Min(v=>v[0]);report.SourceOpeningHeight=openingTop-bottom;
        }
        static void SimplifyCollinear(List<double[]> chain,double reserve)
        {
            for(int i=chain.Count-2;i>0;i--){var a=chain[i-1];var b=chain[i];var c=chain[i+1];double dx=c[0]-a[0],dy=c[1]-a[1],cross=(b[0]-a[0])*dy-(b[1]-a[1])*dx;if(Math.Abs(cross)<=reserve*Math.Sqrt(dx*dx+dy*dy))chain.RemoveAt(i);}
        }
        static StructureProxyFiniteSurfaceUnion.Prepared Prepare(Vector3[] p,int[] ix,Options options,Budget work,CancellationToken token)
        {bool ok=StructureProxyFiniteSurfaceUnion.TryPrepare(p,ix,new StructureProxyFiniteSurfaceUnion.Options{NumericalReserve=options.NumericalReserve,MaximumWork=work.Remaining},token,out var result,out var r);work.Take(r.Work);Need(ok,r.Reason);return result;}
        static bool Cover(StructureProxyFiniteSurfaceUnion.Prepared p,Vector3[] polygon,double distance,bool edge,Budget work,CancellationToken token,out StructureProxyFiniteSurfaceUnion.CoverageProof proof){bool result=StructureProxyFiniteSurfaceUnion.TryCover(p,polygon,distance,edge,token,out proof);work.Take(proof.Work);return result;}
        static double Dot(Vector3 a,Vector3 b)=>(double)a.x*b.x+(double)a.y*b.y+(double)a.z*b.z;
        static Vector3 Project(Vector3 p,Vector3 n,double d){double offset=Dot(p,n)-d;return new Vector3((float)(p.x-n.x*offset),(float)(p.y-n.y*offset),(float)(p.z-n.z*offset));}
        static double Area(Vector3[] p){double area=0;for(int i=1;i<p.Length-1;i++)area+=Vector3.Cross(p[i]-p[0],p[i+1]-p[0]).magnitude*.5;return area;}
        static Vector3[] Tri(Vector3[] p,int[] ix,int f)=>new[]{p[ix[f*3]],p[ix[f*3+1]],p[ix[f*3+2]]};
        static Bounds BoundsOf(Vector3[] p){var b=new Bounds(p[0],Vector3.zero);foreach(var v in p)b.Encapsulate(v);return b;}
        static bool Protected(Vector3[] p,StructureProxySettings policy,bool exclusionOnly)=>Protected(BoundsOf(p),policy,exclusionOnly);
        static bool Protected(Bounds b,StructureProxySettings policy,bool exclusionOnly)=>policy.Regions!=null&&policy.Regions.Any(r=>(r.ExcludeGeometry||(!exclusionOnly&&(r.ProtectBoundary||r.ProtectOpenings)))&&r.Bounds.Intersects(b));
        static double BoundsDistance(Bounds a,Bounds b){var al=a.min;var ah=a.max;var bl=b.min;var bh=b.max;double sum=0;for(int i=0;i<3;i++){double gap=Math.Max(0,Math.Max((double)al[i]-bh[i],(double)bl[i]-ah[i]));sum+=gap*gap;}return Math.Sqrt(sum);}
        static string TriangleHash(StructureProxyResult mesh,int face)=>Hash(w=>{foreach(var p in Tri(mesh.Positions,mesh.Indices,face)){w.Write(p.x);w.Write(p.y);w.Write(p.z);}});
        static string GeometryHash(Vector3[] p,int[] ix)=>Hash(w=>{w.Write(p.Length);foreach(var v in p){w.Write(v.x);w.Write(v.y);w.Write(v.z);}w.Write(ix.Length);foreach(int i in ix)w.Write(i);});
        static string SupportHash(StructureProxyResult current)=>Hash(w=>{foreach(string id in current.TrianglePatchIds)w.Write(id);for(int i=0;i<current.Patches.Length;i++){w.Write(current.Patches[i].Id);w.Write(current.Patches[i].GeometryKind??"");var claims=current.PersistentEvidence.PatchSourceTriangleIds[i];w.Write(claims.Length);foreach(int id in claims)w.Write(id);var owners=current.PersistentEvidence.PatchOwnerIds[i];w.Write(owners.Length);foreach(int id in owners)w.Write(id);}});
        static string PolicyHash(StructureProxySettings policy)=>Hash(w=>{w.Write(policy.Regions?.Length??0);foreach(var r in policy.Regions??Array.Empty<StructureProxyRegion>()){w.Write(r.ProtectBoundary);w.Write(r.ProtectOpenings);w.Write(r.ExcludeGeometry);var b=r.Bounds;foreach(var v in new[]{b.center,b.size}){w.Write(v.x);w.Write(v.y);w.Write(v.z);}}});
        static string Hash(Action<BinaryWriter> write){using(var stream=new MemoryStream()){using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true))write(writer);using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream.ToArray())).Replace("-","").ToLowerInvariant();}}
        static bool Finite(double v)=>!double.IsNaN(v)&&!double.IsInfinity(v);
        static void Need(bool condition,string reason){if(!condition)throw new InvalidOperationException(reason);}
    }
}
