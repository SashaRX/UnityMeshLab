// FoliageLeafMaterials.cs — which of a plant's materials are likely its leaves: a guess the
// Foliage Normals tab offers and the user confirms, by the material's name and by whether it is
// a cutout, as the cards leaves are drawn on are.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class FoliageLeafMaterials
    {
        static readonly string[] LeafWords = { "leaf", "leav", "foliage", "frond", "needle", "grass", "petal", "flower", "blossom", "canopy", "fern", "ivy" };
        static readonly string[] WoodWords = { "bark", "trunk", "stump" };

        internal static bool Likely(Material material) => material && Likely(material.name, VisibilityCutout.IsCutout(material));

        /// <summary>
        /// A name that says leaves, or says bark, decides; a branch, a twig or any other name does not (a branch card
        /// carries leaves), and a name that says both neither: there a cutout is leaves.
        /// </summary>
        internal static bool Likely(string name, bool cutout)
        {
            bool leaf = Says(name, LeafWords), wood = Says(name, WoodWords);
            return leaf == wood ? cutout : leaf;
        }

        static bool Says(string name, string[] words) => words.Any(word => (name ?? "").IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>The likely leaves among a plant's materials, perhaps none; the only material of a plant is its leaves.</summary>
        internal static Material[] Guess(IReadOnlyList<Material> materials) =>
            materials.Count == 1 ? materials.ToArray() : materials.Where(Likely).ToArray();
    }
}
