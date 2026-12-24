namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// A core level's account in words, as the LOD Gen tab and the log show it: what it
    /// reached, its error, and where it stopped above its triangle limit what held it and what would
    /// let it go lighter. Pure: runs anywhere. The words are the tab's labels: the ceiling is the
    /// "triangle limit", a shape edge a "hard edge".
    /// </summary>
    internal static class LodReport
    {
        /// <summary>A level's account in words: what it reached, its error, and what held it where it did not reach its limit.</summary>
        internal static string Note(LodLevel level)
        {
            string error = level.pixel > 0
                ? $"error {Measure(level.error * 1000)} mm ({Measure(level.ErrorPixels)} px, allowed {Measure(level.tolerance / level.pixel)} px)"
                : $"error {Measure(level.error * 1000)} mm (allowed {Measure(level.tolerance * 1000)} mm)";
            string note = level.triangles > level.ceiling
                ? $"{UiNumber.Count(level.triangles)} tris, {UiNumber.Of((float)level.triangles / level.ceiling, "0.#")}× its limit of {UiNumber.Count(level.ceiling)}, {error}."
                : $"{UiNumber.Count(level.triangles)} tris (limit {UiNumber.Count(level.ceiling)}), {error}.";
            if (level.quadLoops > 0) note += $" {UiNumber.Count(level.quadLoops)} edge {(level.quadLoops == 1 ? "loop" : "loops")} of its quads taken out whole.";
            string letGo = LetGo(level);
            if (letGo != null) note += $" To come near its limit it let go {letGo}; keeping them it had {UiNumber.Count(level.trianglesKeepingAll)} tris.";
            if (level.triangles > level.ceiling || level.noLighter)
            {
                note += $" Held by {HeldBy(level)}";
                note += level.trianglesWithoutHold > 0 ? $": without them about {UiNumber.Count(level.trianglesWithoutHold)} tris." : ".";
            }
            if (level.unreduced) note += " No reduction stayed within the error as measured: the level keeps the source's surface.";
            else if (level.overTolerance) note += " Went past its error to reach the limit.";
            if (level.shapeEdgesFreed && letGo == null) note += " Hard edges let go at this distance: kept, they held the level above its limit; the error still bounds its shape.";
            if (level.noLighter) note += " No lighter than the level before: that one stands at the shape's minimum for this error.";
            if (level.triangles > level.ceiling && !level.unreduced)
            {
                note += " " + Advice(level.limit);
                if (level.alsoHeldBy != null)
                    note += string.Concat(System.Linq.Enumerable.Select(level.alsoHeldBy, also => " " + Advice(also)));
            }
            if (level.shapeEdges > 0) note += $" Hard edges kept: {level.shapeEdgesKept}/{level.shapeEdges}.";
            return note;
        }

        static string Measure(float value) => UiNumber.Of(value, "0.##");

        /// <summary>
        /// Why a level carries a warning, in one short sentence: what the live preview writes under the level's
        /// settings, where the whole <see cref="Note"/> is the tooltip. Null when the level is as it was asked.
        /// </summary>
        internal static string Short(LodLevel level)
        {
            if (level.unreduced) return "Nothing lighter stays within its error: it keeps the source's faces.";
            if (level.triangles > level.ceiling)
                return level.trianglesWithoutHold > 0
                    ? $"Held by {HeldBy(level)} (without them about {UiNumber.Count(level.trianglesWithoutHold)})."
                    : $"Held by {HeldBy(level)}.";
            if (LightmapSeamsLetGo(level)) return "Lightmap UVs change: run UV2 Transfer for this level before baking.";
            if (level.noLighter) return "No lighter than the level before.";
            if (level.overTolerance) return "Went past its error to reach its limit.";
            return null;
        }

        /// <summary>The level gave up its lightmap seams to come near its limit: its lightmap UVs no longer fit until they are made again.</summary>
        internal static bool LightmapSeamsLetGo(LodLevel level) => (level.released & LodFeatures.Holds.Uv2Seam) != 0;

        /// <summary>What a level let go to come near its limit, in words with what each costs; null when nothing.</summary>
        internal static string LetGo(LodLevel level)
        {
            if (level.trianglesKeepingAll <= 0) return null;
            var parts = new System.Collections.Generic.List<string>();
            if (level.pruned) parts.Add("small parts (pruned: thin or detached pieces vanish)");
            if ((level.released & LodFeatures.Holds.ColorSeam) != 0) parts.Add("vertex colour seams (colours may blend across them)");
            if (LightmapSeamsLetGo(level)) parts.Add("lightmap (UV2) seams (run UV2 Transfer for this level)");
            if ((level.released & LodFeatures.Holds.Uv0Seam) != 0) parts.Add("texture (UV0) seams (the texture may stretch across them)");
            if (level.shapeEdgesFreed) parts.Add("hard edges (corners soften within the error)");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        /// <summary>What holds a level, in words: one kind, or the kinds that hold it only together (where their seams meet).</summary>
        internal static string HeldBy(LodLevel level)
        {
            if (level.alsoHeldBy == null || level.alsoHeldBy.Length == 0) return LimitName(level.limit);
            var names = new System.Collections.Generic.List<string> { LimitName(level.limit) };
            foreach (var also in level.alsoHeldBy) names.Add(LimitName(also));
            string last = names[names.Count - 1];
            names.RemoveAt(names.Count - 1);
            return string.Join(", ", names) + " and " + last + " together, where they meet";
        }

        /// <summary>What would let a level held by <paramref name="limit"/> go lighter.</summary>
        internal static string Advice(LodLimit limit)
        {
            switch (limit)
            {
                case LodLimit.Tolerance: return "A larger pixel error lets it go lighter, or a lower switching height (LODGroup Inspector, or LOD Setup > LOD Levels).";
                case LodLimit.ShapeEdge: return "A larger hard edge angle lets softer edges go.";
                case LodLimit.Uv0Seam: return "Fewer texture islands let it go lighter.";
                case LodLimit.Uv2Seam: return "Lightmap seams set to Free let it go lighter (run UV2 Transfer for it after).";
                case LodLimit.ColorSeam: return "Fewer vertex colour borders let it go lighter.";
                case LodLimit.MaterialBorder: return "Fewer materials let it go lighter.";
                default: return "";
            }
        }

        internal static string LimitName(LodLimit limit)
        {
            switch (limit)
            {
                case LodLimit.Ceiling: return "its triangle limit";
                case LodLimit.Tolerance: return "the surface: fewer triangles would move it past the error";
                case LodLimit.ShapeEdge: return "hard edges";
                case LodLimit.Uv0Seam: return "texture (UV0) seams";
                case LodLimit.Uv2Seam: return "lightmap (UV2) seams";
                case LodLimit.ColorSeam: return "vertex colour seams";
                case LodLimit.MaterialBorder: return "material borders";
                default: return limit.ToString();
            }
        }
    }
}
