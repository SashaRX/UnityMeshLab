// VertexColorStackEval.cs — a VertexColorStack evaluated over a model's meshes: each layer's
// colour (VertexFields through its ramp, a palette, the colours there), its mask (VertexFields
// joined by VertexBlend.Combine), each softened by VertexSmoothing when the layer asks, then laid
// on by VertexBlend.Composite. Pure data in and out, safe on a worker.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class VertexColorStackEval
    {
        /// <summary>
        /// The stack's colours for each of the model's meshes, in its order (an array per mesh, a colour per vertex).
        /// Null when <paramref name="cancelled"/> answers true between two layers.
        /// </summary>
        public static Color[][] Evaluate(VertexColorStack stack, VertexPaintModel model, Func<bool> cancelled = null)
        {
            if (stack == null || model == null) return null;
            var meshes = model.meshes;
            var results = new Color[meshes.Count][];
            for (int m = 0; m < meshes.Count; m++)
            {
                var mesh = meshes[m];
                var colors = new Color[mesh.VertexCount];
                for (int i = 0; i < colors.Length; i++)
                    colors[i] = stack.startFromExisting
                        ? (mesh.colors != null ? mesh.colors[i] : Color.white)
                        : stack.baseColor;
                results[m] = colors;
            }

            if (stack.layers != null)
                foreach (var layer in stack.layers)
                {
                    if (layer == null || !layer.enabled || layer.opacity <= 0f) continue;
                    if (cancelled != null && cancelled()) return null;
                    for (int m = 0; m < meshes.Count; m++)
                        ApplyLayer(layer, model, meshes[m], results[m]);
                }

            if (stack.finalBlur != null && stack.finalBlur.IsOn)
                for (int m = 0; m < meshes.Count; m++)
                    VertexSmoothing.Apply(results[m], meshes[m], stack.finalBlur);
            if (stack.matchLods)
            {
                var map = VertexLodMatch.Map(meshes, cancelled);
                if (map == null) return null;
                VertexLodMatch.Apply(map, results);
            }
            return results;
        }

        /// <summary>The stack over meshes read on their own, as one model.</summary>
        public static Color[][] Evaluate(VertexColorStack stack, IReadOnlyList<VertexPaintMesh> meshes, Func<bool> cancelled = null)
            => Evaluate(stack, new VertexPaintModel(meshes), cancelled);

        /// <summary>Lays one layer on a mesh's colours in place.</summary>
        public static void ApplyLayer(VertexColorLayer layer, VertexPaintModel model, VertexPaintMesh mesh, Color[] colors)
        {
            if (colors == null || colors.Length == 0) return;
            var write = new[] { layer.writeR, layer.writeG, layer.writeB, layer.writeA };
            var source = Source(layer, model, mesh);
            VertexSmoothing.Apply(source, mesh, layer.sourceBlur, write);
            VertexBlend.Composite(colors, source, layer.blend, layer.opacity, Mask(layer, model, mesh), write);
        }

        /// <summary>The layer's own colour per vertex, before its mask and blend.</summary>
        public static Color[] Source(VertexColorLayer layer, VertexPaintModel model, VertexPaintMesh mesh)
        {
            int n = mesh.VertexCount;
            var src = new Color[n];
            switch (layer.source)
            {
                case VertexColorSourceKind.Ramp:
                {
                    var values = VertexFields.Of(layer.field ?? new VertexColorField(), model, mesh);
                    var ramp = layer.ramp ?? new VertexColorRamp();
                    for (int i = 0; i < n; i++) src[i] = ramp.Evaluate(values[i]);
                    break;
                }
                case VertexColorSourceKind.Palette:
                    for (int i = 0; i < n; i++) src[i] = PaletteColor(layer, mesh, i);
                    break;
                case VertexColorSourceKind.Existing:
                    for (int i = 0; i < n; i++) src[i] = mesh.colors != null ? mesh.colors[i] : Color.white;
                    break;
                case VertexColorSourceKind.Lighting:
                {
                    // No lighting captured (no scene, no root): black, as an unlit surface.
                    var light = model.lighting?.Light(mesh, layer.lightParts);
                    for (int i = 0; i < n; i++)
                    {
                        var c = light != null && i < light.Length ? light[i] * layer.lightExposure : Color.black;
                        c.a = 1f;
                        src[i] = c;
                    }
                    break;
                }
                default:
                    for (int i = 0; i < n; i++) src[i] = layer.color;
                    break;
            }
            return src;
        }

        /// <summary>The layer's mask, 0..1 per vertex, blurred when the layer asks; null where it covers everything.</summary>
        public static float[] Mask(VertexColorLayer layer, VertexPaintModel model, VertexPaintMesh mesh)
        {
            int n = mesh.VertexCount;
            float[] mask = null;
            if (layer.masks != null)
                foreach (var term in layer.masks)
                {
                    if (term == null || !term.enabled || term.field == null) continue;
                    var values = VertexFields.Of(term.field, model, mesh);
                    if (mask == null) mask = values; // the first term is the mask; the next ones join it
                    else VertexBlend.Combine(term.combine, mask, values);
                }
            if (layer.submeshes != -1)
            {
                if (mask == null) { mask = new float[n]; for (int i = 0; i < n; i++) mask[i] = 1f; }
                var submesh = mesh.VertexSubmesh;
                for (int i = 0; i < n; i++)
                    if (!VertexBlend.ReachesSubmesh(layer.submeshes, submesh[i])) mask[i] = 0f;
            }
            return mask != null ? VertexSmoothing.Apply(mask, mesh, layer.maskBlur) : null;
        }

        static Color PaletteColor(VertexColorLayer layer, VertexPaintMesh mesh, int vertex)
        {
            var palette = layer.palette;
            if (palette == null || palette.Count == 0) return Color.white;
            int index;
            switch (layer.paletteBy)
            {
                case VertexColorPaletteBy.Submesh: index = Mathf.Max(0, mesh.VertexSubmesh[vertex]); break;
                case VertexColorPaletteBy.Mesh: index = Mathf.Max(0, mesh.meshIndex); break;
                default: index = (int)(VertexFields.Hash(mesh.ElementKey(vertex), layer.paletteSeed) % (uint)palette.Count); break;
            }
            return palette[index % palette.Count];
        }
    }
}
