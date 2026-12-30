// VertexPaintTests.cs — the vertex paint library (Editor/VertexPaint): fields and their shapes,
// blends and masks, elements kept across LODs, blurs, and the layer stack built from them.
// Pure data: no mesh asset, no scene.

using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace SashaRX.MeshLab.Tests
{
    public class VertexPaintTests
    {
        const float Eps = 1e-4f;

        // A vertical strip of quads from y = 0 to y = height, one quad per unit, in one piece.
        static VertexPaintMesh Strip(int height, int lod = 0)
        {
            var positions = new List<Vector3>();
            var tris = new List<int>();
            for (int y = 0; y <= height; y++) { positions.Add(new Vector3(0, y, 0)); positions.Add(new Vector3(1, y, 0)); }
            for (int y = 0; y < height; y++)
            {
                int a = y * 2;
                tris.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
            }
            var normals = new Vector3[positions.Count];
            for (int i = 0; i < normals.Length; i++) normals[i] = Vector3.back;
            return new VertexPaintMesh { positions = positions.ToArray(), normals = normals, submeshTriangles = new[] { tris.ToArray() }, lodIndex = lod };
        }

        // Separate unit quads along X, at x = 0, 2, 4, …; quad k in submesh k % submeshes.
        static VertexPaintMesh Quads(int count, int submeshes = 1, float shift = 0f, int lod = 0, bool splitSeam = false)
        {
            var positions = new List<Vector3>();
            var subs = new List<int>[submeshes];
            for (int s = 0; s < submeshes; s++) subs[s] = new List<int>();
            for (int k = 0; k < count; k++)
            {
                float x = k * 2 + shift;
                int a = positions.Count;
                positions.AddRange(new[] { new Vector3(x, 0, 0), new Vector3(x + 1, 0, 0), new Vector3(x, 1, 0), new Vector3(x + 1, 1, 0) });
                if (splitSeam)
                {
                    // The second triangle on vertices of its own at the same places: a UV seam down the diagonal.
                    int b = positions.Count;
                    positions.AddRange(new[] { new Vector3(x + 1, 0, 0), new Vector3(x, 1, 0), new Vector3(x + 1, 1, 0) });
                    subs[k % submeshes].AddRange(new[] { a, a + 2, a + 1, b, b + 1, b + 2 });
                }
                else subs[k % submeshes].AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
            }
            var tris = new int[submeshes][];
            for (int s = 0; s < submeshes; s++) tris[s] = subs[s].ToArray();
            return new VertexPaintMesh { positions = positions.ToArray(), submeshTriangles = tris, lodIndex = lod };
        }

        static void AssertColor(Color expected, Color actual)
        {
            for (int c = 0; c < 4; c++) Assert.AreEqual(expected[c], actual[c], Eps, "component " + c + " of " + actual);
        }

        static VertexPaintModel Model(params VertexPaintMesh[] meshes) => new VertexPaintModel(meshes);

        static Color[] Paint(VertexColorStack stack, VertexPaintMesh mesh) => VertexColorStackEval.Evaluate(stack, Model(mesh))[0];

        static VertexColorStack Stack(params VertexColorLayer[] layers)
            => new VertexColorStack { baseColor = Color.black, layers = new List<VertexColorLayer>(layers) };

        // ── fields ──

        [Test]
        public void Linear_RunsFromZeroAtTheBottomToOneAtTheTop()
        {
            var mesh = Strip(4);
            var values = VertexFields.Linear(Model(mesh), mesh, Vector3.up);
            for (int i = 0; i < mesh.VertexCount; i++)
                Assert.AreEqual(mesh.positions[i].y / 4f, values[i], Eps);
        }

        [Test]
        public void Linear_RunsAcrossTheWholeModelSoAnotherLodIsColouredAlike()
        {
            var lod0 = Strip(4, 0);
            var lod1 = Strip(2, 1); // half as tall: the frame is LOD0's
            var model = Model(lod0, lod1);
            var values = VertexFields.Linear(model, lod1, Vector3.up);
            Assert.AreEqual(0.5f, values[lod1.VertexCount - 1], Eps);
        }

        [Test]
        public void Spherical_IsZeroAtTheCentreAndOneAtACorner()
        {
            var mesh = Quads(1);
            var model = Model(mesh);
            var values = VertexFields.Spherical(model, mesh, new Vector3(0, 0, 0.5f));
            Assert.AreEqual(0f, values[0], Eps);
            Assert.AreEqual(Mathf.Sqrt(2f) / 1.5f, values[3], Eps); // the farthest corner is (1, 1, 0 or 1)
        }

        [Test]
        public void Shape_RepeatWithAStepMakesStripes()
        {
            var field = new VertexColorField { repeat = 2f, wrap = VertexColorWrap.Repeat, cut = VertexColorCut.Step, edge = 0.5f };
            Assert.AreEqual(0f, VertexFields.Shape(field, 0.1f), Eps);
            Assert.AreEqual(1f, VertexFields.Shape(field, 0.3f), Eps);
            Assert.AreEqual(0f, VertexFields.Shape(field, 0.6f), Eps);
            Assert.AreEqual(1f, VertexFields.Shape(field, 0.8f), Eps);
        }

        [Test]
        public void Shape_WindowKeepsOnlyTheBand_AndInvertTurnsItOver()
        {
            var field = new VertexColorField { cut = VertexColorCut.Window, edge = 0.4f, edgeHigh = 0.6f };
            Assert.AreEqual(0f, VertexFields.Shape(field, 0.2f), Eps);
            Assert.AreEqual(1f, VertexFields.Shape(field, 0.5f), Eps);
            Assert.AreEqual(0f, VertexFields.Shape(field, 0.8f), Eps);
            field.invert = true;
            Assert.AreEqual(0f, VertexFields.Shape(field, 0.5f), Eps);
        }

        [Test]
        public void Shape_SoftnessBlendsAroundTheEdge()
        {
            var field = new VertexColorField { cut = VertexColorCut.Step, edge = 0.5f, softness = 0.2f };
            Assert.AreEqual(0f, VertexFields.Shape(field, 0.39f), Eps);
            Assert.AreEqual(0.5f, VertexFields.Shape(field, 0.5f), Eps);
            Assert.AreEqual(1f, VertexFields.Shape(field, 0.61f), Eps);
        }

        [Test]
        public void Shape_RemapStretchesTheInputRange()
        {
            var field = new VertexColorField { inMin = 0.25f, inMax = 0.75f };
            Assert.AreEqual(0f, VertexFields.Shape(field, 0.1f), Eps);
            Assert.AreEqual(0.5f, VertexFields.Shape(field, 0.5f), Eps);
            Assert.AreEqual(1f, VertexFields.Shape(field, 0.9f), Eps);
        }

        [Test]
        public void Noise_IsInRangeAndTheSameEveryRun_AndTheSeedChangesIt()
        {
            var mesh = Strip(20);
            var a = VertexFields.Noise(mesh, 0.37f, 4, 0.5f, 7);
            var b = VertexFields.Noise(mesh, 0.37f, 4, 0.5f, 7);
            var c = VertexFields.Noise(mesh, 0.37f, 4, 0.5f, 8);
            bool differs = false;
            for (int i = 0; i < a.Length; i++)
            {
                Assert.That(a[i], Is.InRange(0f, 1f));
                Assert.AreEqual(a[i], b[i]);
                differs |= Mathf.Abs(a[i] - c[i]) > 1e-3f;
            }
            Assert.IsTrue(differs);
        }

        [Test]
        public void Facing_IsOneTowardsTheDirectionAndZeroAway()
        {
            var mesh = Strip(1);
            Assert.AreEqual(1f, VertexFields.Facing(mesh, Vector3.back)[0], Eps);
            Assert.AreEqual(0f, VertexFields.Facing(mesh, Vector3.forward)[0], Eps);
        }

        [Test]
        public void Channel_ReadsAColourComponentAndAUvComponent()
        {
            var mesh = Quads(1);
            mesh.colors = new[] { new Color(0.1f, 0.2f, 0.3f, 0.4f), Color.white, Color.white, Color.white };
            mesh.uvs[2] = new[] { new Vector2(0.6f, 0.7f), Vector2.zero, Vector2.zero, Vector2.zero };
            Assert.AreEqual(0.3f, VertexFields.Channel(mesh, AOTargetChannel.VertexColorB)[0], Eps);
            Assert.AreEqual(0.7f, VertexFields.Channel(mesh, AOTargetChannel.UV2_Y)[0], Eps);
            Assert.AreEqual(0f, VertexFields.Channel(mesh, AOTargetChannel.UV3_X)[0], Eps);
        }

        // ── elements ──

        [Test]
        public void Element_IsOneValueOverAPieceEvenAcrossASeam()
        {
            var mesh = Quads(3, splitSeam: true);
            Model(mesh);
            var values = VertexFields.Element(mesh, 3);
            for (int k = 0; k < 3; k++)
                for (int v = 1; v < 7; v++)
                    Assert.AreEqual(values[k * 7], values[k * 7 + v], "piece " + k);
            Assert.AreNotEqual(values[0], values[7]);
        }

        [Test]
        public void Element_KeepsItsValueOnAnotherLodNearby()
        {
            var lod0 = Quads(5, lod: 0);
            var lod1 = Quads(5, shift: 0.05f, lod: 1); // the same pieces, a little moved
            Model(lod0, lod1);
            var a = VertexFields.Element(lod0, 11);
            var b = VertexFields.Element(lod1, 11);
            for (int k = 0; k < 5; k++) Assert.AreEqual(a[k * 4], b[k * 4], "piece " + k);
        }

        [Test]
        public void Element_OnAnotherLodFarOutsideTheFirstLodsPiecesTakesTheNearest()
        {
            var lod0 = Quads(2, lod: 0);          // pieces centred at x 0.5 and 2.5
            var lod1 = Quads(1, shift: 20f, lod: 1); // a piece far past the second
            Model(lod0, lod1);
            Assert.AreEqual(1, lod1.ElementKey(0));
        }

        // A model is made on the editor's thread, where finding every mesh's elements would hold it.
        [Test]
        public void Element_IsFoundWhenALayerFirstAsksForIt()
        {
            var lod0 = Quads(3, lod: 0);
            var lod1 = Quads(3, shift: 0.05f, lod: 1);
            var model = Model(lod0, lod1);
            VertexColorStackEval.Evaluate(Stack(new VertexColorLayer { source = VertexColorSourceKind.Solid, color = Color.red }), model);
            Assert.IsNull(lod0.elementKeys, "Neither the model nor a layer of one colour needs them");
            Assert.IsNull(lod1.elementKeys);

            // The other LOD first: its keys come from the first LOD's all the same.
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, new[] { lod1.ElementKey(0), lod1.ElementKey(4), lod1.ElementKey(8) });
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, lod0.elementKeys);

            // A model of the second LOD alone numbers its pieces itself.
            Model(lod1);
            Assert.AreEqual(2, lod1.ElementKey(8));
        }

        [Test]
        public void TheFrame_GatheredMeshByMesh_IsTheModelsOwn()
        {
            var a = Strip(3);
            var b = Quads(4, shift: 0.3f);
            var extent = new VertexPaintModel.Extent();
            extent.Add(null);
            extent.Add(a);
            extent.Add(new VertexPaintMesh());
            extent.Add(b);
            Assert.AreEqual(Model(a, b).frame, extent.bounds);
            Assert.AreEqual(new Bounds(), new VertexPaintModel(null).frame);
        }

        [Test]
        public void Submesh_IsTheIndexOverTheLast()
        {
            var mesh = Quads(3, submeshes: 3);
            var values = VertexFields.Submesh(mesh);
            Assert.AreEqual(0f, values[0], Eps);
            Assert.AreEqual(0.5f, values[4], Eps);
            Assert.AreEqual(1f, values[8], Eps);
        }

        // ── blends ──

        [Test]
        public void Mix_EachBlendMode()
        {
            Assert.AreEqual(0.8f, VertexBlend.Mix(VertexColorBlend.Normal, 0.4f, 0.8f), Eps);
            Assert.AreEqual(0.32f, VertexBlend.Mix(VertexColorBlend.Multiply, 0.4f, 0.8f), Eps);
            Assert.AreEqual(1.2f, VertexBlend.Mix(VertexColorBlend.Add, 0.4f, 0.8f), Eps);
            Assert.AreEqual(-0.4f, VertexBlend.Mix(VertexColorBlend.Subtract, 0.4f, 0.8f), Eps);
            Assert.AreEqual(0.88f, VertexBlend.Mix(VertexColorBlend.Screen, 0.4f, 0.8f), Eps);
            Assert.AreEqual(0.64f, VertexBlend.Mix(VertexColorBlend.Overlay, 0.4f, 0.8f), Eps);
            Assert.AreEqual(0.68f, VertexBlend.Mix(VertexColorBlend.Overlay, 0.6f, 0.6f), Eps);
            Assert.AreEqual(0.4f, VertexBlend.Mix(VertexColorBlend.Min, 0.4f, 0.8f), Eps);
            Assert.AreEqual(0.8f, VertexBlend.Mix(VertexColorBlend.Max, 0.4f, 0.8f), Eps);
            Assert.AreEqual(0.4f, VertexBlend.Mix(VertexColorBlend.Difference, 0.4f, 0.8f), Eps);
        }

        [Test]
        public void Composite_WritesOnlyTheMarkedComponents_ByCoverage_Clamped()
        {
            var under = new[] { new Color(0.5f, 0.5f, 0.5f, 0.5f), new Color(0.5f, 0.5f, 0.5f, 0.5f) };
            var over = new[] { Color.white, Color.white };
            VertexBlend.Composite(under, over, VertexColorBlend.Add, 1f, new[] { 1f, 0.5f }, new[] { true, false, false, true });
            Assert.AreEqual(1f, under[0].r, Eps); // 0.5 + 1 clamped
            Assert.AreEqual(0.5f, under[0].g, Eps); // not written
            Assert.AreEqual(0.75f, under[1].r, Eps); // half way to the clamped blend
            Assert.AreEqual(0.75f, under[1].a, Eps);
        }

        [Test]
        public void Combine_JoinsMasks()
        {
            Assert.AreEqual(0.2f, VertexBlend.Combine(VertexColorMaskCombine.Multiply, 0.4f, 0.5f), Eps);
            Assert.AreEqual(0.5f, VertexBlend.Combine(VertexColorMaskCombine.Max, 0.4f, 0.5f), Eps);
            Assert.AreEqual(0.4f, VertexBlend.Combine(VertexColorMaskCombine.Min, 0.4f, 0.5f), Eps);
            Assert.AreEqual(0f, VertexBlend.Combine(VertexColorMaskCombine.Subtract, 0.4f, 0.5f), Eps);
        }

        // ── blur ──

        [Test]
        public void Smoothing_EdgeBlurAveragesNeighbours_AndTheAoBlurIsTheSame()
        {
            var mesh = Strip(4);
            var values = new float[mesh.VertexCount];
            values[4] = 1f; values[5] = 1f; // the middle row lit
            var blur = new VertexColorBlur { edgePasses = 2, edgeStrength = 0.5f };
            var smoothed = VertexSmoothing.Apply((float[])values.Clone(), mesh, blur);
            var ao = VertexAOBaker.BlurAO((float[])values.Clone(), mesh.AllTriangles, mesh.VertexCount, 2, 0.5f, mesh.positions, mesh.normals);
            Assert.Less(smoothed[4], 1f);
            Assert.Greater(smoothed[2], 0f);
            CollectionAssert.AreEqual(ao, smoothed);
        }

        [Test]
        public void Smoothing_ColoursBlurOnlyTheWrittenComponents()
        {
            var mesh = Strip(2);
            var colors = new Color[mesh.VertexCount];
            colors[0] = Color.white;
            VertexSmoothing.Apply(colors, mesh, new VertexColorBlur { edgePasses = 1, edgeStrength = 1f }, new[] { true, false, false, false });
            Assert.Greater(colors[1].r, 0f);
            Assert.AreEqual(1f, colors[0].g, Eps);
            Assert.AreEqual(0f, colors[1].g, Eps);
        }

        [Test]
        public void Smoothing_ColoursBlurAsEachComponentDoesAlone([Values(false, true)] bool crossHardEdges, [Values(false, true)] bool crossUvSeams)
        {
            // The two triangles of a quad meet along a diagonal of doubled vertices; every other one is a hard edge or a UV seam.
            var mesh = Quads(6, splitSeam: true);
            mesh.normals = new Vector3[mesh.VertexCount];
            mesh.uvs[0] = new Vector2[mesh.VertexCount];
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                bool second = i % 7 >= 4;
                mesh.normals[i] = second && i % 2 == 0 ? Vector3.up : Vector3.back;
                mesh.uvs[0][i] = second && i % 3 == 0 ? Vector2.one : Vector2.zero;
            }
            var random = new System.Random(3);
            var blur = new VertexColorBlur
            {
                edgePasses = 3, edgeStrength = 0.4f, crossHardEdges = crossHardEdges, crossUvSeams = crossUvSeams,
                spacePasses = 2, spaceStrength = 0.7f, spaceRadius = 0.8f,
            };
            // The second time over what the first left with the mesh.
            for (int time = 0; time < 2; time++)
            {
                var colors = new Color[mesh.VertexCount];
                for (int i = 0; i < colors.Length; i++)
                    colors[i] = new Color((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble());
                var alone = new float[4][];
                for (int c = 0; c < 4; c++)
                {
                    var edges = VertexSmoothing.Edges(System.Array.ConvertAll(colors, color => color[c]), mesh.AllTriangles, mesh.VertexCount,
                        blur.edgePasses, blur.edgeStrength, mesh.positions, mesh.normals, mesh.uvs[0], crossHardEdges, crossUvSeams);
                    alone[c] = VertexSmoothing.Space(edges, mesh.positions, blur.spacePasses, blur.spaceStrength, blur.spaceRadius);
                }
                VertexSmoothing.Apply(colors, mesh, blur);
                for (int c = 0; c < 4; c++) CollectionAssert.AreEqual(alone[c], System.Array.ConvertAll(colors, color => color[c]));
            }
        }

        [Test]
        public void Smoothing_AMeshKeepsWhatItsBlursWorkOver()
        {
            var mesh = Quads(3);
            var links = mesh.EdgeLinks(true, false);
            Assert.AreNotSame(links, mesh.EdgeLinks(false, true));
            Assert.AreSame(links, mesh.EdgeLinks(true, false));
            var grid = mesh.SpaceGrid(0.5f);
            for (int step = 1; step < 4; step++) mesh.SpaceGrid(0.5f + step);
            Assert.AreSame(grid, mesh.SpaceGrid(0.5f), "A few radii are kept.");
            for (int step = 1; step < 5; step++) mesh.SpaceGrid(10f + step);
            Assert.AreNotSame(grid, mesh.SpaceGrid(0.5f), "Not every radius a dragged setting went through.");
        }

        // ── the stack ──

        [Test]
        public void Stack_SolidIsTheOldSolidColour()
        {
            var mesh = Quads(2);
            foreach (var c in Paint(VertexColorStack.Solid(Color.red), mesh)) AssertColor(Color.red, c);
        }

        [Test]
        public void Stack_GradientWithBandsOnTop()
        {
            var mesh = Strip(4);
            var gradient = new VertexColorLayer
            {
                source = VertexColorSourceKind.Ramp,
                field = new VertexColorField { direction = Vector3.up },
                ramp = VertexColorRamp.Of(new VertexColorRampStop(0, Color.black), new VertexColorRampStop(1, Color.white)),
            };
            // Red stripes where the same height field, repeated twice, is past its middle.
            var stripes = new VertexColorLayer { color = Color.red, writeA = false };
            stripes.masks.Add(new VertexColorMaskTerm
            {
                field = new VertexColorField { direction = Vector3.up, repeat = 2, wrap = VertexColorWrap.Repeat, cut = VertexColorCut.Step, edge = 0.5f },
            });
            var colors = Paint(Stack(gradient, stripes), mesh);
            AssertColor(Color.black, colors[0]);                 // y 0: under the first stripe
            AssertColor(Color.red, colors[2]);                   // y 1: half of the first repeat, a stripe
            AssertColor(new Color(0.5f, 0.5f, 0.5f, 1f), colors[4]); // y 2: wraps to 0, the gradient
            AssertColor(Color.red, colors[6]);                   // y 3
        }

        [Test]
        public void Stack_MultiplyByHalfOpacityNoise_StaysUnderTheBase()
        {
            var mesh = Strip(10);
            var noise = new VertexColorLayer
            {
                source = VertexColorSourceKind.Ramp, blend = VertexColorBlend.Multiply, opacity = 0.5f,
                field = new VertexColorField { kind = VertexColorFieldKind.Noise, frequency = 0.5f },
            };
            var stack = new VertexColorStack { baseColor = new Color(0.8f, 0.8f, 0.8f, 1f), layers = { noise } };
            foreach (var c in Paint(stack, mesh))
            {
                Assert.That(c.r, Is.InRange(0.4f - Eps, 0.8f + Eps));
                Assert.AreEqual(c.r, c.g, Eps);
            }
        }

        [Test]
        public void Stack_PaletteByElementPaintsEachPieceOneColour_AndBySubmeshInOrder()
        {
            var mesh = Quads(6, submeshes: 3);
            var palette = new List<Color> { Color.red, Color.green, Color.blue };
            var byElement = new VertexColorLayer { source = VertexColorSourceKind.Palette, palette = palette, paletteSeed = 5 };
            var colors = Paint(Stack(byElement), mesh);
            for (int k = 0; k < 6; k++)
                for (int v = 1; v < 4; v++) AssertColor(colors[k * 4], colors[k * 4 + v]);

            var bySubmesh = new VertexColorLayer { source = VertexColorSourceKind.Palette, palette = palette, paletteBy = VertexColorPaletteBy.Submesh };
            colors = Paint(Stack(bySubmesh), mesh);
            for (int k = 0; k < 6; k++) AssertColor(palette[k % 3], colors[k * 4]);
        }

        [Test]
        public void Stack_SubmeshMaskAndElementFractionMask()
        {
            var mesh = Quads(4, submeshes: 2);
            var onlySecond = new VertexColorLayer { color = Color.white, submeshes = 1 << 1 };
            var colors = Paint(Stack(onlySecond), mesh);
            AssertColor(Color.black, colors[0]);
            AssertColor(Color.white, colors[4]);

            // Half the pieces at random: an element field cut at 0.5.
            var mesh2 = Quads(200);
            var half = new VertexColorLayer { color = Color.white };
            half.masks.Add(new VertexColorMaskTerm { field = new VertexColorField { kind = VertexColorFieldKind.Element, cut = VertexColorCut.Step, edge = 0.5f, seed = 1 } });
            colors = Paint(Stack(half), mesh2);
            int lit = 0;
            for (int k = 0; k < 200; k++) if (colors[k * 4].r > 0.5f) lit++;
            Assert.That(lit, Is.InRange(70, 130));
        }

        [Test]
        public void Stack_StartsFromTheExistingColours_AndAMaskBlurSoftensAHardEdge()
        {
            var mesh = Strip(6);
            mesh.colors = new Color[mesh.VertexCount];
            for (int i = 0; i < mesh.colors.Length; i++) mesh.colors[i] = new Color(0, 0, 1, 1);
            var top = new VertexColorLayer { color = Color.red, writeB = false };
            top.masks.Add(new VertexColorMaskTerm { field = new VertexColorField { direction = Vector3.up, cut = VertexColorCut.Step, edge = 0.5f } });
            var stack = new VertexColorStack { startFromExisting = true, layers = { top } };
            var hard = Paint(stack, mesh);
            Assert.AreEqual(1f, hard[0].b, Eps);              // B kept
            Assert.AreEqual(0f, hard[4].r, Eps);              // y 2 under the edge
            Assert.AreEqual(1f, hard[6].r, Eps);              // y 3 on it

            top.maskBlur = new VertexColorBlur { edgePasses = 2, edgeStrength = 0.5f };
            var soft = Paint(stack, mesh);
            Assert.That(soft[4].r, Is.InRange(0.01f, 0.99f));
        }

        [Test]
        public void Stack_CloneIsDeep()
        {
            var stack = VertexColorStack.Solid(Color.red);
            stack.layers[0].masks.Add(new VertexColorMaskTerm());
            var copy = stack.Clone();
            copy.layers[0].color = Color.blue;
            copy.layers[0].masks[0].field.edge = 0.9f;
            copy.layers[0].palette.Add(Color.black);
            Assert.AreEqual(Color.red, stack.layers[0].color);
            Assert.AreEqual(0.5f, stack.layers[0].masks[0].field.edge, Eps);
            Assert.AreEqual(3, stack.layers[0].palette.Count);
        }

        [Test]
        public void Stack_CancelledBetweenLayersGivesNothing()
        {
            var stack = Stack(new VertexColorLayer(), new VertexColorLayer());
            Assert.IsNull(VertexColorStackEval.Evaluate(stack, Model(Quads(1)), () => true));
        }

        [Test]
        public void Ramp_InterpolatesBetweenStops_InAnyOrder()
        {
            var ramp = VertexColorRamp.Of(new VertexColorRampStop(1, Color.white), new VertexColorRampStop(0, Color.black), new VertexColorRampStop(0.5f, Color.red));
            AssertColor(Color.red, ramp.Evaluate(0.5f));
            AssertColor(new Color(0.5f, 0, 0, 1), ramp.Evaluate(0.25f));
            AssertColor(Color.white, ramp.Evaluate(2f));
        }

        [Test]
        public void Ramp_FromGradient_KeepsNoMoreStopsThanAGradientShows()
        {
            var g = new Gradient();
            var colours = new GradientColorKey[8];
            var alphas = new GradientAlphaKey[8];
            for (int i = 0; i < 8; i++)
            {
                colours[i] = new GradientColorKey(Color.white * (i / 7f), i / 7f);
                alphas[i] = new GradientAlphaKey(1f, i / 7f + 0.05f);
            }
            g.SetKeys(colours, alphas);

            var ramp = VertexColorRamp.FromGradient(g);

            Assert.That(ramp.stops.Count, Is.LessThanOrEqualTo(VertexColorRamp.MaxStops));
            Assert.That(VertexColorRamp.FromGradient(ramp.ToGradient()).stops.Count, Is.EqualTo(ramp.stops.Count));
        }

        [Test]
        public void Ramp_FixedHasBandsInsteadOfABlend()
        {
            var ramp = VertexColorRamp.Of(new VertexColorRampStop(1, Color.white), new VertexColorRampStop(0.25f, Color.black), new VertexColorRampStop(0.5f, Color.red));
            ramp.mode = GradientMode.Fixed;
            AssertColor(Color.black, ramp.Evaluate(0f));
            AssertColor(Color.black, ramp.Evaluate(0.25f));
            AssertColor(Color.red, ramp.Evaluate(0.26f));
            AssertColor(Color.red, ramp.Evaluate(0.5f));
            AssertColor(Color.white, ramp.Evaluate(0.51f));
            AssertColor(Color.white, ramp.Clone().Evaluate(0.51f));
            ramp.stops.RemoveAt(0);
            AssertColor(Color.red, ramp.Evaluate(0.9f));
        }

        [Test]
        public void Ramp_KeepsTheModeOfTheGradientItIsMadeFrom([Values(GradientMode.Blend, GradientMode.Fixed)] GradientMode mode)
        {
            var ramp = VertexColorRamp.FromGradient(Bands(mode));
            Assert.AreEqual(mode, ramp.mode);
            Assert.AreEqual(mode, ramp.ToGradient().mode);
        }

        [Test]
        public void Ramp_TakesEachKeysOwnColour([Values(GradientMode.Blend, GradientMode.Fixed)] GradientMode mode)
        {
            var stops = VertexColorRamp.FromGradient(Bands(mode)).stops;
            AssertColor(Color.black, stops[0].color);
            AssertColor(Color.red, stops[1].color);
            AssertColor(Color.white, stops[2].color);
        }

        static Gradient Bands(GradientMode mode)
        {
            var gradient = new Gradient { mode = mode };
            gradient.SetKeys(new[] { new GradientColorKey(Color.black, 0.25f), new GradientColorKey(Color.red, 0.5f), new GradientColorKey(Color.white, 1f) },
                // Two keys, each at a colour key's time: to a lone one Unity adds another at 0, which is a stop more.
                new[] { new GradientAlphaKey(1f, 0.25f), new GradientAlphaKey(1f, 1f) });
            return gradient;
        }
}
}
