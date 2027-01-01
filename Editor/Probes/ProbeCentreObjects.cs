using System;
using System.Collections.Generic;
using UnityEngine;

namespace SashaRX.MeshLab
{
    // Which objects the rules say move in play (ProbeSceneRules.centreComponents: a network door, a breakable pane), for one
    // read of a scene: a component's type is held against the names once, not once an object, and an object above many others
    // is asked once. The names are those of the moment it is made. Main thread.
    internal sealed class ProbeCentreObjects
    {
        private readonly HashSet<string> _names = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<Type, bool> _types = new Dictionary<Type, bool>();
        private readonly Dictionary<Transform, bool> _inside = new Dictionary<Transform, bool>();
        private readonly List<Component> _own = new List<Component>();

        public ProbeCentreObjects(ProbeSceneRules rules)
        {
            if (rules.centreComponents == null)
                return;
            foreach (string name in rules.centreComponents)
            {
                if (!string.IsNullOrWhiteSpace(name))
                    _names.Add(name.Trim());
            }
        }

        // Whether the rules name any component.
        public bool Any => _names.Count > 0;

        // Whether a component is of a type the rules name, by the class name or with its namespace. A missing script is of none.
        public bool Marks(Component component)
        {
            if (component == null)
                return false;
            var type = component.GetType();
            if (!_types.TryGetValue(type, out bool named))
            {
                named = _names.Contains(type.Name) || _names.Contains(type.FullName);
                _types.Add(type, named);
            }
            return named;
        }

        // Whether an object carries such a component.
        public bool IsOne(GameObject gameObject)
        {
            if (!Any)
                return false;
            gameObject.GetComponents(_own);
            return _own.Exists(Marks);
        }

        // Whether an object is part of a moving one: itself or an object above it.
        public bool IsPart(Transform transform)
        {
            if (!Any || transform == null)
                return false;
            if (!_inside.TryGetValue(transform, out bool part))
            {
                part = IsOne(transform.gameObject) || IsPart(transform.parent);
                _inside.Add(transform, part);
            }
            return part;
        }
    }
}
