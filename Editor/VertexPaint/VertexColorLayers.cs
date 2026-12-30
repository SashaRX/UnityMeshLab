// VertexColorLayers.cs — a layer stack of vertex colours, as data: what each layer fills (a
// colour, a field through a colour ramp, a palette by element / submesh / mesh, the colours
// already there), where (masks from the same fields, shaped into thresholds, windows and
// bands), how it mixes with the layers under it (blend, opacity, which of R G B A it writes).
// Evaluation is VertexColorStackEval's; nothing here reads a mesh or touches a Unity object,
// so a stack cloned on the main thread is safe to evaluate on a worker.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>How a layer's colour mixes with the colour under it, per component (a = under, b = layer).</summary>
    internal enum VertexColorBlend
    {
        Normal,     // b
        Multiply,   // a·b
        Add,        // a+b
        Subtract,   // a−b
        Screen,     // 1−(1−a)(1−b)
        Overlay,    // a<½ ? 2ab : 1−2(1−a)(1−b)
        Min,        // min(a,b)
        Max,        // max(a,b)
        Difference, // |a−b|
    }

    /// <summary>What a layer fills with.</summary>
    internal enum VertexColorSourceKind
    {
        Solid,     // one colour
        Ramp,      // a field's value through a colour ramp
        Palette,   // a palette's colour per element, submesh or mesh
        Existing,  // the colours the mesh carries now
        Lighting,  // the light the scene gives the vertex (the model's IVertexLighting)
    }

    /// <summary>What a Lighting fill adds up.</summary>
    [Flags]
    internal enum VertexLightParts
    {
        None = 0,
        Direct = 1,    // the scene's realtime and mixed lights, shadowed
        Ambient = 2,   // the scene's ambient (flat, trilight or skybox probe)
        Probes = 4,    // the light probes at the object
        Lightmap = 8,  // the baked lightmap at the vertex's lightmap UV
    }

    /// <summary>
    /// The light at each vertex of a model's mesh, for a Lighting fill: captured on the main thread with the
    /// model, read from a worker. A result is the same for the same mesh and parts, so it may be kept.
    /// </summary>
    internal interface IVertexLighting
    {
        Color[] Light(VertexPaintMesh mesh, VertexLightParts parts);
    }

    /// <summary>What a palette is picked by.</summary>
    internal enum VertexColorPaletteBy
    {
        [InspectorName("Piece")]
        Element,  // a connected piece of the mesh, its vertices welded by position: random colour of the palette
        Submesh,  // the submesh's index, in palette order
        Mesh,     // the mesh's index in the model, in palette order
    }

    /// <summary>The scalar a field reads at a vertex, before it is shaped.</summary>
    internal enum VertexColorFieldKind
    {
        Linear,     // along a direction across the model's bounds: 0 at one side, 1 at the other
        Radial,     // distance from an axis through the centre (a cylinder), 1 at the farthest corner of the bounds
        Spherical,  // distance from the centre, 1 at the farthest corner of the bounds
        Noise,      // 3D gradient noise in model units, in octaves
        [InspectorName("Piece")]
        Element,    // a random value per piece of the mesh, the same over the piece
        Submesh,    // the submesh's index over the last index
        Channel,    // a channel the mesh carries: a vertex colour component or a UV component
        Facing,     // how much the normal faces a direction: 0 away, ½ across, 1 towards
    }

    /// <summary>What happens past 0..1 once a field is remapped and repeated.</summary>
    internal enum VertexColorWrap { Clamp, Repeat, PingPong }

    /// <summary>How a shaped field is cut: left smooth, a step at an edge, or a window between two edges.</summary>
    internal enum VertexColorCut { Smooth, Step, Window }

    /// <summary>How a mask term joins the terms before it.</summary>
    internal enum VertexColorMaskCombine { Multiply, Max, Min, Subtract }

    /// <summary>One colour stop of a ramp.</summary>
    [Serializable]
    internal struct VertexColorRampStop
    {
        public float time;
        public Color color;
        public VertexColorRampStop(float time, Color color) { this.time = time; this.color = color; }
    }

    /// <summary>
    /// A colour ramp, linear between its stops or, in Fixed mode, each stop's own colour from the stop before it up to its
    /// time (Unity's Gradient is native and kept off workers).
    /// </summary>
    [Serializable]
    internal sealed class VertexColorRamp
    {
        public List<VertexColorRampStop> stops = new List<VertexColorRampStop>
        {
            new VertexColorRampStop(0f, Color.black),
            new VertexColorRampStop(1f, Color.white),
        };
        // Blend or Fixed: Perceptual Blend is not worked out and is taken as Blend.
        public GradientMode mode = GradientMode.Blend;

        public static VertexColorRamp Of(params VertexColorRampStop[] stops)
            => new VertexColorRamp { stops = new List<VertexColorRampStop>(stops) };

        /// <summary>The colour at <paramref name="t"/> (clamped to 0..1); white when the ramp has no stop.</summary>
        public Color Evaluate(float t)
        {
            if (stops == null || stops.Count == 0) return Color.white;
            t = Mathf.Clamp01(t);
            int count = stops.Count;
            // Stops are usually few and sorted; take the pair around t without sorting every call.
            int below = -1, above = -1;
            for (int i = 0; i < count; i++)
            {
                float s = stops[i].time;
                if (s <= t && (below < 0 || s >= stops[below].time)) below = i;
                if (s >= t && (above < 0 || s < stops[above].time)) above = i;
            }
            if (below < 0) return stops[above].color;
            if (above < 0) return stops[below].color;
            if (mode == GradientMode.Fixed) return stops[above].color;
            float t0 = stops[below].time, t1 = stops[above].time;
            if (t1 - t0 <= 1e-6f) return stops[below].color;
            return Color.LerpUnclamped(stops[below].color, stops[above].color, (t - t0) / (t1 - t0));
        }

        /// <summary>The most stops a ramp keeps: what a Unity GradientField can show and edit.</summary>
        public const int MaxStops = 8;

        /// <summary>From a Unity Gradient (main thread): its colour and alpha keys merged into stops.</summary>
        public static VertexColorRamp FromGradient(Gradient gradient)
        {
            if (gradient == null) return new VertexColorRamp();
            bool isFixed = gradient.mode == GradientMode.Fixed;
            var ramp = new VertexColorRamp
            {
                stops = new List<VertexColorRampStop>(),
                mode = isFixed ? GradientMode.Fixed : GradientMode.Blend,
            };
            var times = new SortedSet<float>();
            foreach (var k in gradient.colorKeys) times.Add(k.time);
            foreach (var k in gradient.alphaKeys) times.Add(k.time);
            // A GradientField holds 8 keys: a ramp keeps no more stops than it can show, so editing it in the
            // field never drops stops it held. Past 8 the colour keys' times stay (alpha read at them).
            if (times.Count > MaxStops) times = new SortedSet<float>(gradient.colorKeys.Select(k => k.time).Take(MaxStops));
            float before = 0f;
            foreach (float t in times)
            {
                // A fixed colour changes at its key: it is read inside its band, not on the edge.
                ramp.stops.Add(new VertexColorRampStop(t, gradient.Evaluate(isFixed ? (before + t) * 0.5f : t)));
                before = t;
            }
            return ramp;
        }

        /// <summary>As a Unity Gradient (main thread), for a GradientField; a ramp of more than 8 stops keeps the first 8.</summary>
        public Gradient ToGradient()
        {
            var g = new Gradient { mode = mode };
            var list = new List<VertexColorRampStop>(stops ?? new List<VertexColorRampStop>());
            list.Sort((x, y) => x.time.CompareTo(y.time));
            if (list.Count > MaxStops) list.RemoveRange(MaxStops, list.Count - MaxStops);
            if (list.Count == 0) list.Add(new VertexColorRampStop(0f, Color.white));
            var ck = new GradientColorKey[list.Count];
            var ak = new GradientAlphaKey[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                ck[i] = new GradientColorKey(list[i].color, list[i].time);
                ak[i] = new GradientAlphaKey(list[i].color.a, list[i].time);
            }
            g.SetKeys(ck, ak);
            return g;
        }

        public VertexColorRamp Clone() => new VertexColorRamp { stops = new List<VertexColorRampStop>(stops ?? new List<VertexColorRampStop>()), mode = mode };
    }

    /// <summary>
    /// A scalar per vertex: what it reads (kind and its settings), then its shape — remapped from
    /// [inMin, inMax] to 0..1, repeated <see cref="repeat"/> times with a wrap, cut into a step or a
    /// window, inverted. Repeat with a Step cut makes stripes; with a Window, bands.
    /// </summary>
    [Serializable]
    internal sealed class VertexColorField
    {
        public VertexColorFieldKind kind = VertexColorFieldKind.Linear;
        // Linear / Radial / Facing: a direction in the model's frame (normalised on use).
        public Vector3 direction = Vector3.up;
        // Radial / Spherical: the centre, in the bounds' own 0..1 coordinates.
        public Vector3 center = new Vector3(0.5f, 0.5f, 0.5f);
        // Noise: cycles per model unit, octaves, each octave's weight against the one before.
        public float frequency = 1f;
        public int octaves = 3;
        public float roughness = 0.5f;
        // Noise and Element: which random pattern.
        public int seed;
        // Channel: the channel read.
        public AOTargetChannel channel = AOTargetChannel.VertexColorR;

        // ── shape ──
        public float inMin = 0f;
        public float inMax = 1f;
        public float repeat = 1f;
        public VertexColorWrap wrap = VertexColorWrap.Clamp;
        public VertexColorCut cut = VertexColorCut.Smooth;
        // Step: the edge. Window: from edge to edgeHigh.
        public float edge = 0.5f;
        public float edgeHigh = 1f;
        // The width the cut's edges blend over; 0 cuts hard.
        public float softness = 0f;
        public bool invert;

        public VertexColorField Clone() => (VertexColorField)MemberwiseClone();
    }

    /// <summary>One term of a layer's mask: a field, joined to the terms before it.</summary>
    [Serializable]
    internal sealed class VertexColorMaskTerm
    {
        public bool enabled = true;
        public VertexColorMaskCombine combine = VertexColorMaskCombine.Multiply;
        public VertexColorField field = new VertexColorField { cut = VertexColorCut.Step };

        public VertexColorMaskTerm Clone() => new VertexColorMaskTerm { enabled = enabled, combine = combine, field = field?.Clone() };
    }

    /// <summary>
    /// A blur over the vertices, the Vertex AO bake's two: along the mesh's edges (stopping at hard
    /// edges and UV seams unless told to cross them), then in space within a radius, crossing every seam.
    /// Off while both pass counts are 0.
    /// </summary>
    [Serializable]
    internal sealed class VertexColorBlur
    {
        public int edgePasses;
        public float edgeStrength = 0.5f;
        public bool crossHardEdges = true;
        public bool crossUvSeams = true;
        public int spacePasses;
        public float spaceStrength = 0.5f;
        // In model units.
        public float spaceRadius = 0.1f;

        public bool IsOn => edgePasses > 0 || (spacePasses > 0 && spaceRadius > 0f);
        public VertexColorBlur Clone() => (VertexColorBlur)MemberwiseClone();
    }

    /// <summary>One layer of the stack.</summary>
    [Serializable]
    internal sealed class VertexColorLayer
    {
        public string name = "Layer";
        public bool enabled = true;
        public VertexColorBlend blend = VertexColorBlend.Normal;
        public float opacity = 1f;
        // Which components the layer writes; the others keep the colour under it.
        public bool writeR = true, writeG = true, writeB = true, writeA = true;

        public VertexColorSourceKind source = VertexColorSourceKind.Solid;
        public Color color = Color.white;
        public VertexColorField field = new VertexColorField();
        public VertexColorRamp ramp = new VertexColorRamp();
        public VertexColorPaletteBy paletteBy = VertexColorPaletteBy.Element;
        public List<Color> palette = new List<Color> { Color.red, Color.green, Color.blue };
        public int paletteSeed;
        // A Lighting fill: what it adds up, times the exposure.
        public VertexLightParts lightParts = VertexLightParts.Direct | VertexLightParts.Ambient;
        public float lightExposure = 1f;

        // The submeshes the layer reaches, a bit each (bit 31 for 31 and up); -1 reaches all.
        public int submeshes = -1;
        public List<VertexColorMaskTerm> masks = new List<VertexColorMaskTerm>();
        // Softens the layer's own colour (a noise, the edges between palette pieces) before it mixes in.
        public VertexColorBlur sourceBlur = new VertexColorBlur();
        // Softens the mask's edges (a hard step, a band) before it mixes in.
        public VertexColorBlur maskBlur = new VertexColorBlur();

        public VertexColorLayer Clone()
        {
            var copy = (VertexColorLayer)MemberwiseClone();
            copy.field = field?.Clone();
            copy.ramp = ramp?.Clone();
            copy.palette = palette != null ? new List<Color>(palette) : new List<Color>();
            copy.sourceBlur = sourceBlur?.Clone();
            copy.maskBlur = maskBlur?.Clone();
            copy.masks = new List<VertexColorMaskTerm>();
            if (masks != null) foreach (var m in masks) if (m != null) copy.masks.Add(m.Clone());
            return copy;
        }
    }

    /// <summary>The stack: what it starts from, then its layers bottom to top.</summary>
    [Serializable]
    internal sealed class VertexColorStack
    {
        // Start from the colours the mesh carries (white where it carries none), else from baseColor.
        public bool startFromExisting;
        public Color baseColor = Color.white;
        public List<VertexColorLayer> layers = new List<VertexColorLayer>();
        // Softens the whole result, every component, after the last layer.
        public VertexColorBlur finalBlur = new VertexColorBlur();
        // Every lower LOD takes the first LOD's colours at its nearest point, after the blur: LODs switch alike.
        public bool matchLods = true;

        /// <summary>A stack of one solid layer: what a Solid Color variant was.</summary>
        public static VertexColorStack Solid(Color color)
            => new VertexColorStack
            {
                baseColor = color,
                layers = new List<VertexColorLayer> { new VertexColorLayer { name = "Solid", color = color } },
            };

        /// <summary>A layer of the stack fills with the scene's light: the model needs its lighting captured.</summary>
        public bool NeedsLighting
        {
            get
            {
                if (layers == null) return false;
                foreach (var l in layers)
                    if (l != null && l.enabled && l.source == VertexColorSourceKind.Lighting) return true;
                return false;
            }
        }

        /// <summary>The parts of the light the stack's Lighting layers add up, together.</summary>
        public VertexLightParts LightParts
        {
            get
            {
                var parts = VertexLightParts.None;
                if (layers == null) return parts;
                foreach (var l in layers)
                    if (l != null && l.enabled && l.source == VertexColorSourceKind.Lighting) parts |= l.lightParts;
                return parts;
            }
        }

        /// <summary>
        /// The colours the meshes carry come into the result: laid over its own result such a stack would count twice.
        /// </summary>
        public bool ReadsColours => startFromExisting || layers != null && layers.Exists(l => l != null && l.enabled &&
            (l.source == VertexColorSourceKind.Existing || l.source == VertexColorSourceKind.Ramp && ReadsColour(l.field) ||
             l.masks != null && l.masks.Exists(term => term != null && term.enabled && ReadsColour(term.field))));

        static bool ReadsColour(VertexColorField field) =>
            field != null && field.kind == VertexColorFieldKind.Channel && VertexChannels.IsColor(field.channel);

        /// <summary>A deep copy, to hand to a worker while the settings stay editable.</summary>
        public VertexColorStack Clone()
        {
            var copy = new VertexColorStack { startFromExisting = startFromExisting, baseColor = baseColor, finalBlur = finalBlur?.Clone(), matchLods = matchLods };
            if (layers != null) foreach (var l in layers) if (l != null) copy.layers.Add(l.Clone());
            return copy;
        }
    }
}
