// CollisionPalette.cs — the colours of the Collision tab that are no state of the interface:
// the method a collider was made by, as the Scene view and the 3D view draw its edges and the
// key under the result names it. One place, so the key and the views cannot drift apart.
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static class CollisionPalette
    {
        /// <summary>The methods that make a collider, in the order of the key.</summary>
        internal static readonly CollisionPlan.Method[] Made =
        {
            CollisionPlan.Method.Proxy, CollisionPlan.Method.Wrap, CollisionPlan.Method.Lod,
            CollisionPlan.Method.Compound, CollisionPlan.Method.Hull, CollisionPlan.Method.Primitive,
        };

        static readonly Color Proxy = new Color(.35f, .72f, 1f);
        static readonly Color Wrap = new Color(1f, .45f, .9f);
        static readonly Color Lod = new Color(.85f, .85f, .85f);
        static readonly Color Compound = new Color(1f, .6f, .2f);
        static readonly Color Hull = new Color(.35f, .9f, .4f);
        static readonly Color Primitive = new Color(1f, .88f, .25f);

        /// <summary>The colour of a collider made by the method; a method that makes none has the proxy's.</summary>
        internal static Color Of(CollisionPlan.Method method)
        {
            switch (method)
            {
                case CollisionPlan.Method.Wrap: return Wrap;
                case CollisionPlan.Method.Lod: return Lod;
                case CollisionPlan.Method.Compound: return Compound;
                case CollisionPlan.Method.Hull: return Hull;
                case CollisionPlan.Method.Primitive: return Primitive;
                default: return Proxy;
            }
        }

        /// <summary>The colour of a collider that is not the picked row's: seen behind it, not in its way.</summary>
        internal static Color Faded(CollisionPlan.Method method)
        {
            var colour = Of(method);
            colour.a = .2f;
            return colour;
        }

        /// <summary>
        /// An edge's colour where the model stands in front of it: a collider's edges lie mostly just under the surface, so
        /// they are drawn through it as well, faintly, and a shape is seen whole and not as scraps.
        /// </summary>
        internal static Color Behind(Color colour)
        {
            colour.a *= .4f;
            return colour;
        }

        /// <summary>What a collider in the method's colour is, for the key.</summary>
        internal static string Says(CollisionPlan.Method method)
        {
            switch (method)
            {
                case CollisionPlan.Method.Wrap: return "A shell wrapped around the part: one mesh, not convex.";
                case CollisionPlan.Method.Lod: return "One of the part's LOD meshes as it is.";
                case CollisionPlan.Method.Compound: return "A few convex shapes of the part's own pieces, a hull or a box each.";
                case CollisionPlan.Method.Hull: return "The part's convex hull.";
                case CollisionPlan.Method.Primitive: return "A box, a capsule or a sphere around the part.";
                default: return "The part's own pieces as one mesh: boxes and hulls where they follow it, simplified surfaces where none does.";
            }
        }
    }
}
