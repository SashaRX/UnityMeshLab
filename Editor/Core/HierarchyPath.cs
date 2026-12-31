using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// An object's path in the Hierarchy, "root/parent/name": how reports, room keys, notes and logs say which object they
    /// mean. Two objects of one name under one parent have one path.
    /// </summary>
    internal static class HierarchyPath
    {
        /// <summary>The path of an object, its own name last; empty for none.</summary>
        internal static string Of(Transform node)
        {
            var names = new List<string>();
            for (var current = node; current != null; current = current.parent)
                names.Add(current.name);
            names.Reverse();
            return string.Join("/", names);
        }
    }
}
