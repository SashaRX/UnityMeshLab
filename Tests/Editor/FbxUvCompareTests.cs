// FbxUvCompareTests.cs — which UV channels of a working mesh are the file's, told from the values of the file's corners
// (FbxUvCompare): the same faces are no edit, a value far from every one the file has at its point is, and what lies
// between is left to an untagged import.
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class FbxUvCompareTests
    {
        static float[] Positions(params (float x, float y)[] points) => points.SelectMany(p => new[] { p.x, p.y, 0f }).ToArray();
        static Vector2[] Uvs(params (float x, float y)[] uvs) => uvs.Select(uv => new Vector2(uv.x, uv.y)).ToArray();

        // Two triangles of one square as the file has them, a corner of its own for each: the lightmap UV is split along the
        // diagonal, UV0 is not.
        static FbxUvCompare.Side File() => new FbxUvCompare.Side
        {
            positions = Positions((0, 0), (1, 0), (1, 1), (0, 0), (1, 1), (0, 1)),
            uv0 = Uvs((0, 0), (1, 0), (1, 1), (0, 0), (1, 1), (0, 1)),
            values = Uvs((.1f, .1f), (.4f, .1f), (.4f, .4f), (.6f, .6f), (.9f, .9f), (.6f, .9f)),
            faces = new[] { 0, 1, 2, 3, 4, 5 }, faceSizes = new[] { 3, 3 },
        };

        // The same as a working mesh may hold it: other vertices, the second triangle first and begun at another corner, one
        // vertex that no face uses.
        static FbxUvCompare.Side Mesh() => new FbxUvCompare.Side
        {
            positions = Positions((0, 1), (0, 0), (1, 1), (7, 7), (1, 1), (0, 0), (1, 0)),
            uv0 = Uvs((0, 1), (0, 0), (1, 1), (9, 9), (1, 1), (0, 0), (1, 0)),
            values = Uvs((.6f, .9f), (.6f, .6f), (.9f, .9f), (9, 9), (.4f, .4f), (.1f, .1f), (.4f, .1f)),
            faces = new[] { 2, 0, 1, 5, 6, 4 }, faceSizes = new[] { 3, 3 },
        };

        [Test]
        public void TheSameFacesInAnotherOrderAreKept()
            => Assert.AreEqual(FbxUvCompare.Answer.Kept, FbxUvCompare.Compare(Mesh(), File()));

        [Test]
        public void ZeroIsZeroWhateverItsSign()
        {
            var mesh = Mesh();
            for (int i = 0; i < mesh.positions.Length; i++) if (mesh.positions[i] == 0f) mesh.positions[i] = -0f;
            Assert.AreEqual(FbxUvCompare.Answer.Kept, FbxUvCompare.Compare(mesh, File()));
        }

        [Test]
        public void AValueFarFromTheFilesIsAnEdit()
        {
            var mesh = Mesh();
            mesh.values[6] = new Vector2(.4f, .1f + 2 * FbxUvCompare.Far);
            Assert.AreEqual(FbxUvCompare.Answer.Edited, FbxUvCompare.Compare(mesh, File()));
        }

        // Unity's import makes one value of two that lie near each other: only an untagged import can tell that from an edit.
        [Test]
        public void AValueNearTheFilesIsLeftToAnImport()
        {
            var mesh = Mesh();
            mesh.values[6] = new Vector2(.4f, .1f + .5f * FbxUvCompare.Far);
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(mesh, File()));
        }

        [TestCase(.003999f, false)]
        [TestCase(.004f, false)]
        [TestCase(.004001f, true)]
        public void FarIsInclusiveOnEachAxis(float offset, bool edited)
        {
            var mesh = Mesh();
            var file = File();
            file.values[1] = Vector2.zero;
            mesh.values[6] = new Vector2(-offset, offset);
            Assert.AreEqual(edited ? FbxUvCompare.Answer.Edited : FbxUvCompare.Answer.Unsure,
                FbxUvCompare.Compare(mesh, file));
        }

        [Test]
        public void ReplacingOneFaceByADuplicateIsNotKept()
        {
            var mesh = Mesh();
            System.Array.Copy(mesh.faces, 0, mesh.faces, 3, 3);
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(mesh, File()));
        }

        // The two values of the diagonal exchanged between its triangles: each is a value the file has at that point.
        [Test]
        public void ValuesOfOnePointGivenToEachOthersFacesAreNotKept()
        {
            var mesh = Mesh();
            (mesh.values[1], mesh.values[5]) = (mesh.values[5], mesh.values[1]);
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(mesh, File()));
        }

        // Two faces on one another differ in UV0 alone: their lightmap UVs exchanged are an edit that places cannot show.
        [Test]
        public void CoincidentFacesAreToldApartByUv0()
        {
            FbxUvCompare.Side Doubled(params (float x, float y)[] values) => new FbxUvCompare.Side
            {
                positions = Positions((0, 0), (1, 0), (0, 1), (0, 0), (1, 0), (0, 1)),
                uv0 = Uvs((0, 0), (1, 0), (0, 1), (2, 2), (3, 2), (2, 3)),
                values = Uvs(values), faces = new[] { 0, 1, 2, 3, 4, 5 }, faceSizes = new[] { 3, 3 },
            };
            var file = Doubled((.1f, .1f), (.2f, .1f), (.1f, .2f), (.5f, .5f), (.6f, .5f), (.5f, .6f));
            var same = Doubled((.1f, .1f), (.2f, .1f), (.1f, .2f), (.5f, .5f), (.6f, .5f), (.5f, .6f));
            var exchanged = Doubled((.5f, .5f), (.6f, .5f), (.5f, .6f), (.1f, .1f), (.2f, .1f), (.1f, .2f));
            Assert.AreEqual(FbxUvCompare.Answer.Kept, FbxUvCompare.Compare(same, file));
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(exchanged, file));
        }

        // Alike in UV0 too, they differ in what is not compared here: values exchanged between them look the same as values kept.
        [TestCase(.5f)] [TestCase(0f)]
        public void CoincidentFacesAlikeInUv0AreLeftToAnImport(float apart)
        {
            FbxUvCompare.Side Doubled() => new FbxUvCompare.Side
            {
                positions = Positions((0, 0), (1, 0), (0, 1), (0, 0), (1, 0), (0, 1)),
                uv0 = Uvs((0, 0), (1, 0), (0, 1), (0, 0), (1, 0), (0, 1)),
                values = Uvs((.1f, .1f), (.2f, .1f), (.1f, .2f), (.1f + apart, .1f), (.2f + apart, .1f), (.1f + apart, .2f)),
                faces = new[] { 0, 1, 2, 3, 4, 5 }, faceSizes = new[] { 3, 3 },
            };
            Assert.AreEqual(apart > 0f ? FbxUvCompare.Answer.Unsure : FbxUvCompare.Answer.Kept, FbxUvCompare.Compare(Doubled(), Doubled()));
        }

        [Test]
        public void AFaceTheMeshLostIsNotKept()
        {
            var mesh = Mesh();
            mesh.faces = mesh.faces.Take(3).ToArray();
            mesh.faceSizes = new[] { 3 };
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(mesh, File()));
        }

        // An untagged import joins the two corners of a face without area and leaves the face out; the tagged one keeps it.
        [Test]
        public void AFaceWithTwoCornersTheSameDoesNotCount()
        {
            var file = File();
            file.faces = file.faces.Concat(new[] { 0, 0, 1 }).ToArray();
            file.faceSizes = new[] { 3, 3, 3 };
            Assert.AreEqual(FbxUvCompare.Answer.Kept, FbxUvCompare.Compare(Mesh(), file));
            Assert.AreEqual(FbxUvCompare.Answer.Kept, FbxUvCompare.Compare(file, File()));
        }

        [Test]
        public void AQuadWithThreeDistinctCornersCanStillCarryAnEdit()
        {
            var file = File();
            var mesh = File();
            file.faces = file.faces.Concat(new[] { 0, 1, 2, 0 }).ToArray();
            mesh.faces = mesh.faces.Concat(new[] { 3, 1, 2, 3 }).ToArray();
            file.faceSizes = mesh.faceSizes = new[] { 3, 3, 4 };
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(mesh, file));
            Assert.IsFalse(FbxUvCompare.Keeps(mesh, file));
        }

        [Test]
        public void QuadsAreComparedByTheirFourCorners()
        {
            FbxUvCompare.Side Quad(params int[] face) => new FbxUvCompare.Side
            {
                positions = Positions((0, 0), (1, 0), (1, 1), (0, 1)), values = Uvs((0, 0), (1, 0), (1, 1), (0, 1)),
                faces = face, faceSizes = new[] { 4 },
            };
            Assert.AreEqual(FbxUvCompare.Answer.Kept, FbxUvCompare.Compare(Quad(2, 3, 0, 1), Quad(0, 1, 2, 3)));
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(Quad(3, 2, 1, 0), Quad(0, 1, 2, 3)), "Turned over, it is another face.");
        }

        // Kept or not, asked of the faces alone: other vertices and another UV0 are no edit of the lightmap UV, one value is, and
        // so are faces on one another that only UV0 could tell apart.
        [Test]
        public void TheFacesAloneTellAValueThatIsNotTheFiles()
        {
            FbxUvCompare.Side mesh = Mesh(), file = File();
            mesh.uv0 = file.uv0 = null;
            Assert.IsTrue(FbxUvCompare.Keeps(mesh, file));
            mesh.values[1].x += 1e-6f;
            Assert.IsFalse(FbxUvCompare.Keeps(mesh, file));
            mesh = Mesh();
            mesh.uv0 = null;
            mesh.faces = mesh.faces.Take(3).ToArray();
            mesh.faceSizes = new[] { 3 };
            Assert.IsFalse(FbxUvCompare.Keeps(mesh, file), "A face is gone.");
            file.positions = Positions((0, 0), (1, 0), (1, 1), (0, 0), (1, 0), (1, 1));
            Assert.IsFalse(FbxUvCompare.Keeps(file, file), "The two may have changed places.");
        }

        // What an import shows of the file's values: a postprocessor's own in their place are told from them, a corner that has
        // none cannot confirm a match. Corners outside the faces do not count.
        [Test]
        public void AnImportWithOtherValuesThanTheFilesIsTold()
        {
            var import = File();
            var own = import.values.SelectMany(uv => new double[] { uv.x, uv.y }).ToArray();
            Assert.IsTrue(FbxUvCompare.ShowsOwnValues(import, own));
            own[2] += 1e-5;
            Assert.IsFalse(FbxUvCompare.ShowsOwnValues(import, own), "A postprocessor can move UVs by less than Far.");
            own[2] = double.NaN;
            Assert.IsFalse(FbxUvCompare.ShowsOwnValues(import, own));
            own[2] = import.values[1].x;
            own[8] += 2 * FbxUvCompare.Far;
            Assert.IsFalse(FbxUvCompare.ShowsOwnValues(import, own));
            import.faces = import.faces.Where(c => c != 4).ToArray();
            Assert.IsTrue(FbxUvCompare.ShowsOwnValues(import, own));
        }

        [Test]
        public void TaggedComponentsUseTheSameFloatKeysAsCorners()
        {
            var import = File();
            import.values[0] = new Vector2(-0f, .5f);
            var own = import.values.SelectMany(uv => new double[] { uv.x, uv.y }).ToArray();
            own[0] = 0d;
            own[1] = .5d + 1e-10;
            Assert.IsTrue(FbxUvCompare.ShowsOwnValues(import, own));
            own[1] = System.BitConverter.Int32BitsToSingle(System.BitConverter.SingleToInt32Bits(.5f) + 1);
            Assert.IsFalse(FbxUvCompare.ShowsOwnValues(import, own), "One float step is a different corner value.");
            own[1] = double.NaN;
            import.values[0].y = float.NaN;
            Assert.IsFalse(FbxUvCompare.ShowsOwnValues(import, own), "Two missing values cannot confirm a match.");
        }

        [Test]
        public void AFileThatCannotBeReadTellsNothing()
        {
            var unknown = File();
            unknown.faces[4] = -1;
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(Mesh(), unknown));
            var without = File();
            without.values = null;
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(Mesh(), without));
        }

        // A mesh with points elsewhere (moved, or a compressed import's) shows an edit only where a point is the file's.
        [Test]
        public void PointsTheFileDoesNotHaveShowNothing()
        {
            var mesh = Mesh();
            for (int i = 0; i < mesh.positions.Length; i++) mesh.positions[i] += 5f;
            for (int i = 0; i < mesh.values.Length; i++) mesh.values[i] += Vector2.one;
            Assert.AreEqual(FbxUvCompare.Answer.Unsure, FbxUvCompare.Compare(mesh, File()));
        }
    }
}
