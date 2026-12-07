using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    /// <summary>CoACD takes a closed mesh: welding, its closed test, and a doorway kept open.</summary>
    public class CollisionCoacdTests
    {
        // A wall 4 wide, 3 high, 0.2 thick with a doorway 1 wide and 2 high cut from its bottom
        // edge: the outline extruded along z, closed and wound outwards.
        static void Wall(out Vector3[] positions, out int[] indices)
        {
            var outline = new[] { new Vector2(0, 0), new Vector2(1.5f, 0), new Vector2(1.5f, 2), new Vector2(2.5f, 2),
                new Vector2(2.5f, 0), new Vector2(4, 0), new Vector2(4, 3), new Vector2(0, 3) };
            positions = new Vector3[16];
            for (int i = 0; i < 8; i++)
            {
                positions[i] = new Vector3(outline[i].x, outline[i].y, 0);
                positions[i + 8] = new Vector3(outline[i].x, outline[i].y, .2f);
            }
            var cap = new[] { 0, 1, 2, 0, 2, 7, 2, 3, 7, 3, 6, 7, 3, 4, 5, 3, 5, 6 };
            var list = new List<int>();
            for (int t = 0; t < cap.Length; t += 3)
            {
                list.AddRange(new[] { cap[t], cap[t + 2], cap[t + 1] });
                list.AddRange(new[] { cap[t] + 8, cap[t + 1] + 8, cap[t + 2] + 8 });
            }
            for (int i = 0; i < 8; i++)
            {
                int j = (i + 1) % 8;
                list.AddRange(new[] { i, j, j + 8, i, j + 8, i + 8 });
            }
            indices = list.ToArray();
        }

        // The wall as a model stores it: every face with its own corners (split at hard edges).
        static void Split(Vector3[] positions, int[] indices, out Vector3[] split, out int[] faces)
        {
            split = new Vector3[indices.Length];
            faces = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                split[i] = positions[indices[i]];
                faces[i] = i;
            }
        }

        [Test]
        public void WeldingJoinsSplitCornersAndDropsFacesWithoutArea()
        {
            Wall(out var positions, out var indices);
            Split(positions, indices, out var split, out var faces);
            var withDegenerate = new List<int>(faces) { 0, 0, 1 };
            CollisionCoacd.Weld(split, withDegenerate.ToArray(), out var welded, out var weldedFaces);
            Assert.AreEqual(16, welded.Length);
            Assert.AreEqual(indices.Length, weldedFaces.Length);
            Assert.IsFalse(CollisionCoacd.Closed(faces), "Split corners: no edge has its reverse.");
            Assert.IsTrue(CollisionCoacd.Closed(weldedFaces));
        }

        [Test]
        public void AnOpenOrMisWoundMeshIsNotClosed()
        {
            Wall(out _, out var indices);
            Assert.IsTrue(CollisionCoacd.Closed(indices));
            var open = new List<int>(indices);
            open.RemoveRange(3, 3);
            Assert.IsFalse(CollisionCoacd.Closed(open.ToArray()), "A face missing: open.");
            var turned = (int[])indices.Clone();
            (turned[1], turned[2]) = (turned[2], turned[1]);
            Assert.IsFalse(CollisionCoacd.Closed(turned), "A face wound the other way.");
            Assert.IsFalse(CollisionCoacd.Closed(new int[0]));
        }

        [Test]
        public void AnOpenMeshIsLeftToVhacdWithoutCallingCoacd()
        {
            Wall(out var positions, out var indices);
            var open = new List<int>(indices);
            open.RemoveRange(0, 3);
            var status = CollisionCoacd.Decompose(positions, open.ToArray(), CollisionCoacd.DefaultConcavity, 8, 32, out var hulls);
            Assert.AreEqual(CollisionCoacd.Status.NotClosed, status);
            Assert.IsEmpty(hulls);
        }

        [Test]
        public void ConcavityZeroMeansTheDefaultAndOutOfRangeIsRefused()
        {
            Assert.AreEqual(CollisionCoacd.DefaultConcavity, CollisionCoacd.Concavity(0));
            Assert.AreEqual(.2f, CollisionCoacd.Concavity(.2f));
            Assert.IsTrue(CollisionCoacd.ValidConcavity(0));
            Assert.IsFalse(CollisionCoacd.ValidConcavity(-.1f));
            Assert.IsFalse(CollisionCoacd.ValidConcavity(1.5f));
            Assert.IsFalse(CollisionCoacd.ValidConcavity(float.NaN));
        }

        [Test]
        public void ADoorwayStaysOpen()
        {
            Wall(out var positions, out var indices);
            Split(positions, indices, out var split, out var faces);
            CollisionCoacd.Status status;
            List<CollisionCoacd.Hull> hulls;
            try
            {
                status = CollisionCoacd.Decompose(split, faces, CollisionCoacd.DefaultConcavity, 8, 32, out hulls);
            }
            catch (System.EntryPointNotFoundException)
            {
                Assert.Ignore("The native plugin in this checkout was built before CoACD.");
                return;
            }
            Assert.AreEqual(CollisionCoacd.Status.Ok, status);
            Assert.GreaterOrEqual(hulls.Count, 2, "The doorway splits the wall.");
            foreach (var hull in hulls)
            {
                float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue;
                foreach (var p in hull.positions)
                {
                    minX = Mathf.Min(minX, p.x);
                    maxX = Mathf.Max(maxX, p.x);
                    minY = Mathf.Min(minY, p.y);
                }
                bool spansDoor = minX < 1.5f && maxX > 2.5f;
                Assert.IsTrue(!spansDoor || minY > 1.99f, "A hull closes the doorway.");
                Assert.GreaterOrEqual(hull.positions.Length, 4);
                Assert.LessOrEqual(hull.positions.Length, 32 + 4, "Hulls keep about the corners asked for.");
            }
        }
    }
}
