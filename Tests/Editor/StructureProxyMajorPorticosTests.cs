using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public sealed class StructureProxyMajorPorticosTests
    {
        sealed class Fixture
        {
            internal readonly List<Vector3> Points = new List<Vector3>();
            internal readonly List<int> Indices = new List<int>(), Faces = new List<int>();
            internal readonly List<string> Families = new List<string>();
            internal int Add(Vector3[] p, int[] indices, string family)
            {
                int owner = Families.Count, first = Points.Count; Families.Add(family); Points.AddRange(p);
                Indices.AddRange(indices.Select(i => i + first)); Faces.AddRange(Enumerable.Repeat(owner, indices.Length / 3)); return owner;
            }
            internal int Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, string family) =>
                Add(new[] { a, b, c, d }, new[] { 0, 1, 2, 0, 2, 3 }, family);
            internal int Box(float x0, float x1, float y0, float y1, float z0, float z1, string family) =>
                Add(new[] { new Vector3(x0,y0,z0),new Vector3(x1,y0,z0),new Vector3(x1,y0,z1),new Vector3(x0,y0,z1),
                    new Vector3(x0,y1,z0),new Vector3(x1,y1,z0),new Vector3(x1,y1,z1),new Vector3(x0,y1,z1) },
                    new[] { 0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7 },family);
            internal StructureProxyInput Input() => new StructureProxyInput { Positions = Points.ToArray(), Indices = Indices.ToArray(),
                FaceOwners = Faces.ToArray(), SourceTriangleIds = Enumerable.Range(0, Faces.Count).Select(i => 1007 + i * 11).ToArray(),
                FaceMaterials = new int[Faces.Count], Up = Vector3.up,
                Owners = Families.Select((s,i) => new StructureProxySourceOwner { NodeId = i + 1, SourceMeshId = s, GeometrySignature = s }).ToArray(),
                Nodes = Enumerable.Range(0,Families.Count + 1).Select(i => new StructureProxySourceNode { ParentId = i == 0 ? -1 : 0,
                    RelativePath = "Unrelated name " + i }).ToArray() };
        }

        static Fixture Source(bool columns = true)
        {
            var f = new Fixture();
            f.Quad(new Vector3(-3,5,0),new Vector3(3,5,0),new Vector3(3,5,3),new Vector3(-3,5,3),"cap");
            f.Box(-3,3,4.5f,5.2f,2.7f,3,"molding");
            if (columns) { f.Box(-2.8f,-2.3f,.5f,4.5f,2.2f,2.7f,"column"); f.Box(2.3f,2.8f,.5f,4.5f,2.2f,2.7f,"column"); }
            f.Quad(new Vector3(-2.5f,.5f,0),new Vector3(-2.5f,.5f,2.5f),new Vector3(-2.5f,4.5f,2.5f),new Vector3(-2.5f,4.5f,0),"left");
            f.Quad(new Vector3(-2.5f,.5f,2.5f),new Vector3(2.5f,.5f,2.5f),new Vector3(2.5f,4.5f,2.5f),new Vector3(-2.5f,4.5f,2.5f),"front");
            f.Quad(new Vector3(2.5f,.5f,2.5f),new Vector3(2.5f,.5f,0),new Vector3(2.5f,4.5f,0),new Vector3(2.5f,4.5f,2.5f),"right");
            f.Box(-3.3f,3.3f,0,.5f,0,3.5f,"podium");
            return f;
        }

        static StructureProxyMajorFacadeScaffold.WallPanel[] Walls() => new[] {
            new StructureProxyMajorFacadeScaffold.WallPanel { Id="body", A=new Vector3(-10,0,0),B=new Vector3(10,0,0),Normal=Vector3.forward,Bottom=0,Top=12 } };
        static StructureProxyMajorPorticos.Options Options() => new StructureProxyMajorPorticos.Options { Enabled=true,MinimumCapArea=12 };
        static StructureProxyMajorPorticos.Result Build(StructureProxyInput input, StructureProxySettings settings = null,
            StructureProxyMajorFacadeScaffold.WallPanel[] walls = null) => StructureProxyMajorPorticos.Build(input,walls??Walls(),settings??new StructureProxySettings(),Options());

        [Test] public void SourceOnlyFamilyRestoresColumnsAndSharesCapFloorAnchors()
        {
            var input=Source().Input();var before=(Vector3[])input.Positions.Clone();var result=Build(input);
            Assert.AreEqual(1,result.Families.Count);var f=result.Families.Single();Assert.AreEqual(5,f.Components.Length);
            Assert.AreEqual(54,f.Components.Sum(p=>p.Indices.Length/3));
            foreach(var p in f.Components.Where(p=>p.Kind=="MajorPorticoSupport"))
            { Assert.AreEqual(f.PlatformTop,p.Bottom);Assert.AreEqual(f.CapBottom,p.Top); }
            Assert.AreEqual(2,f.Diagnostic.Columns);Assert.AreEqual(3,f.Diagnostic.WallPanels);
            Assert.IsTrue(f.Components.All(p=>p.SourceTriangleIds.All(id=>input.SourceTriangleIds.Contains(id))));
            CollectionAssert.AreEqual(before,input.Positions);
        }

        [Test] public void VestibuleUsesSharedCornersAndLeavesRearBodyOpen()
        {
            var f=Build(Source().Input()).Families.Single();var walls=f.Components.Single(p=>p.Kind=="MajorPorticoWalls");
            Assert.AreEqual(8,walls.Positions.Length);Assert.AreEqual(6,walls.Indices.Length/3);
            Assert.IsTrue(walls.Positions.All(p=>Mathf.Approximately(p.y,f.PlatformTop)||Mathf.Approximately(p.y,f.CapBottom)));
            Assert.AreEqual(2,f.ReplacementDomains.Length);
            foreach(var d in f.ReplacementDomains)
            { Assert.IsTrue(d.Top>d.Bottom);Assert.IsTrue(d.Footprint.All(p=>Mathf.Abs(Vector3.Dot(p,d.Up))<1e-6f)); }
        }

        [Test] public void AdjacentLongBandIsNotSilentlyIncludedInPorticoOwnership()
        {
            var source=Source();int adjacent=source.Box(-8,-2.8f,4.5f,5.2f,0,.4f,"adjacent-broad-band");
            var family=Build(source.Input()).Families.Single();Assert.IsFalse(family.OwnerIds.Contains(adjacent));
        }

        [Test] public void ThinFacadeDecorationBecomesExplicitBakeDonor()
        {
            var source=Source();int donor=source.Box(-.7f,.7f,1,3.5f,2.5f,2.8f,"window-decoration");
            var family=Build(source.Input()).Families.Single();CollectionAssert.Contains(family.BakeDonorOwnerIds,donor);
            Assert.IsFalse(family.StructuralOwnerIds.Contains(donor));
        }

        [Test] public void RepeatedSubstantialSupportsAreRequired()
        {
            Assert.IsEmpty(Build(Source(false).Input()).Families);
            var input=Source().Input();input.Owners[2].GeometrySignature="different";
            Assert.IsEmpty(Build(input).Families);
        }

        [Test] public void CaptureUpCanBeAnyAxisWithoutOwnerLocalYAssumptions()
        {
            var input=Source().Input();Vector3 Rotate(Vector3 p)=>new Vector3(p.y,p.z,p.x);
            input.Positions=input.Positions.Select(Rotate).ToArray();input.Up=Rotate(Vector3.up);
            var walls=Walls();walls[0].A=Rotate(walls[0].A);walls[0].B=Rotate(walls[0].B);walls[0].Normal=Rotate(walls[0].Normal);
            var family=Build(input,walls:walls).Families.Single();
            Assert.That(family.Components.Single(p=>p.Kind=="MajorPorticoCap").Positions.Max(p=>Vector3.Dot(p,input.Up)),Is.EqualTo(5.2f).Within(1e-4f));
        }

        [Test] public void WholeFamilyIntersectingProtectionIsNotEmitted()
        {
            var input=Source().Input();var settings=new StructureProxySettings {Regions=new[]{new StructureProxyRegion {
                Bounds=new Bounds(new Vector3(0,5,1.5f),Vector3.one),ProtectBoundary=true}}};
            Assert.IsEmpty(Build(input,settings).Families);
        }

        [Test] public void ExistingVestibulePanelsAreReferencedWithoutMovingOrDuplicatingThem()
        {
            var input=Source().Input();var walls=new List<StructureProxyMajorFacadeScaffold.WallPanel>(Walls());
            foreach(int owner in new[]{4,5,6})
            {
                int face=Array.IndexOf(input.FaceOwners,owner);Vector3 a=input.Positions[input.Indices[3*face]],
                    b=input.Positions[input.Indices[3*face+1]],c=input.Positions[input.Indices[3*face+2]];
                walls.Add(new StructureProxyMajorFacadeScaffold.WallPanel {Id="existing:"+owner,A=a-Vector3.up*.5f,B=b-Vector3.up*.5f,
                    Normal=Vector3.Cross(b-a,c-a).normalized,Bottom=.5f,Top=4.5f,OwnerIds=new[]{owner},PatchIds=new[]{"source:"+owner},
                    SourceTriangleIds=input.SourceTriangleIds.Where((id,f)=>input.FaceOwners[f]==owner).ToArray()});
            }
            var oldA=walls.Select(w=>w.A).ToArray();var family=Build(input,walls:walls.ToArray()).Families.Single();
            Assert.IsTrue(family.UsesExistingVestibuleWalls);Assert.AreEqual(3,family.ReusedWalls.Length);
            Assert.AreEqual(48,family.NewComponents.Sum(p=>p.Indices.Length/3));Assert.AreEqual(6,family.Diagnostic.ReusedWallTriangles);
            Assert.IsFalse(family.NewComponents.Any(p=>p.Kind=="MajorPorticoWalls"));
            foreach(var reference in family.ReusedWalls)
            {
                var original=walls.Single(w=>w.Id==reference.Id);
                Assert.AreEqual(original.A+Vector3.up*original.Bottom,reference.Positions[0]);
                CollectionAssert.AreEqual(original.SourceTriangleIds,reference.SourceTriangleIds);
                Assert.That(reference.ProposedProjectedCoverage,Is.EqualTo(1).Within(1e-6));
            }
            CollectionAssert.AreEqual(oldA,walls.Select(w=>w.A).ToArray());
        }

        [Test] public void SelectionDomainsContainEveryEmittedCornerIncludingProjectingSupports()
        {
            var input=Source().Input();
            // Substantial base envelopes may project slightly beyond the cap. A simplified hull
            // can cut these corners off even though the emitted support must remain unchanged.
            foreach(int owner in new[]{2,3})
                foreach(int vertex in input.FaceOwners.Select((o,f)=>new{o,f}).Where(x=>x.o==owner)
                    .SelectMany(x=>input.Indices.Skip(x.f*3).Take(3)).Distinct())
                    input.Positions[vertex]+=Vector3.right*(owner==2?-.35f:.35f);
            var family=Build(input).Families.Single();
            foreach(var part in family.Components)
                foreach(var p in part.Positions)
                    Assert.IsTrue(family.ReplacementDomains.Any(d=>
                        Vector3.Dot(p,d.Up)>=d.Bottom-1e-5f&&Vector3.Dot(p,d.Up)<=d.Top+1e-5f&&
                        StructureProxyMajorAttachments.Inside(new Vector2(Vector3.Dot(p,family.Along),Vector3.Dot(p,family.Outward)),
                            d.Footprint.Select(q=>new Vector2(Vector3.Dot(q,family.Along),Vector3.Dot(q,family.Outward))).ToList(),1e-5f)),
                        "Emitted corner falls outside its selection masks: "+part.Id);
        }

        [Test] public void CancellationDoesNotPublishPartialFamily()
        {
            Assert.Throws<OperationCanceledException>(()=>StructureProxyMajorPorticos.Build(Source().Input(),Walls(),new StructureProxySettings(),Options(),new CancellationToken(true)));
        }
    }
}
