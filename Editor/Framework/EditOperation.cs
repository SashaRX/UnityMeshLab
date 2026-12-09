// EditOperation.cs — an operation of a tab as the level it changes: which levels of the
// selected object (EditTargetChain) it can write to, and which one it writes to now.
//
// An operation that rewrites meshes changes the model file and has no choice. One that
// changes objects and components (a LODGroup, a collider, a name) can change the object in
// its scene, as overrides of its instance, or a prefab of its chain: by default the prefab
// closest to the instance (the one it is made from), the instance or another prefab of the
// chain when the user picks it. The pick is kept per operation.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>An operation of a tab and the levels it can change.</summary>
    internal sealed class EditOperation
    {
        internal EditOperation(string id, string name, params EditLevel[] levels)
        {
            if (levels == null || levels.Length == 0) throw new ArgumentException("An operation changes at least one level.", nameof(levels));
            Id = id; Name = name; Levels = levels;
        }

        /// <summary>The key its pick is kept under ("Cleanup.FixScene").</summary>
        internal string Id { get; }

        /// <summary>Its name as its button says it.</summary>
        internal string Name { get; }

        /// <summary>The levels it can write to.</summary>
        internal IReadOnlyList<EditLevel> Levels { get; }

        internal bool Changes(EditLevel level) => Levels.Contains(level);
    }

    /// <summary>The level an operation writes to on a chain: the links it may take, the default, the user's pick.</summary>
    internal static class EditTargetChoice
    {
        /// <summary>The links of <paramref name="chain"/> that <paramref name="operation"/> can write to, from the instance on.</summary>
        internal static List<EditTargetLink> Choices(EditOperation operation, EditTargetChain chain)
        {
            if (operation == null || chain == null) return new List<EditTargetLink>();
            // A prefab open in Prefab Mode is edited where it stands, as an instance is.
            return chain.Links.Where(link => operation.Changes(link.Level)
                || link.OpenInPrefabMode && operation.Changes(EditLevel.Instance)).ToList();
        }

        /// <summary>
        /// The link the operation writes to: the kept pick when the chain has it, else the nearest
        /// prefab when the operation can change a prefab, else its first choice; null when it has none.
        /// </summary>
        internal static EditTargetLink Target(EditOperation operation, EditTargetChain chain, string pick)
        {
            var choices = Choices(operation, chain);
            if (choices.Count == 0) return null;
            var picked = Find(choices, pick);
            if (picked != null) return picked;
            return choices.FirstOrDefault(l => l.Level == EditLevel.Prefab) ?? choices[0];
        }

        /// <summary>The link <paramref name="operation"/> writes to now on <paramref name="chain"/>.</summary>
        internal static EditTargetLink Target(EditOperation operation, EditTargetChain chain) => Target(operation, chain, KeptPick(operation));

        /// <summary>The link a kept pick names: "instance", "model", or "prefab:N", the Nth prefab from the instance (0 the nearest).</summary>
        internal static EditTargetLink Find(IReadOnlyList<EditTargetLink> choices, string pick)
        {
            if (string.IsNullOrEmpty(pick)) return null;
            if (pick == "instance") return choices.FirstOrDefault(l => l.Level == EditLevel.Instance);
            if (pick == "model") return choices.FirstOrDefault(l => l.Level == EditLevel.Model);
            if (pick.StartsWith("prefab:", StringComparison.Ordinal) && int.TryParse(pick.Substring(7), out int n) && n >= 0)
            {
                var prefabs = choices.Where(l => l.Level == EditLevel.Prefab).ToList();
                return n < prefabs.Count ? prefabs[n] : null;
            }
            return null;
        }

        /// <summary>The words a pick of <paramref name="link"/> is kept as (<see cref="Find"/>).</summary>
        internal static string PickOf(IReadOnlyList<EditTargetLink> choices, EditTargetLink link)
        {
            if (link == null) return null;
            switch (link.Level)
            {
                case EditLevel.Instance: return "instance";
                case EditLevel.Model: return "model";
                default: return "prefab:" + choices.Where(l => l.Level == EditLevel.Prefab).ToList().IndexOf(link);
            }
        }

        static string PrefKey(EditOperation operation) => MeshLabWindowPreferences.Key("EditTarget." + operation.Id);

        /// <summary>The user's kept pick for <paramref name="operation"/>; null when none.</summary>
        internal static string KeptPick(EditOperation operation) => EditorPrefs.GetString(PrefKey(operation), null);

        internal static void Keep(EditOperation operation, string pick)
        {
            if (string.IsNullOrEmpty(pick)) EditorPrefs.DeleteKey(PrefKey(operation));
            else EditorPrefs.SetString(PrefKey(operation), pick);
        }

    }
}
