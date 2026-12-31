// ColliderStep.cs — the Colliders step. Every collision node (MeshNaming.IsCollision: _COL,
// _COL_Hull{N}, _Collider, _Collision; found by MeshHygieneUtility.FindCollisionObjects, or at any
// depth: AnyDepth) that carries a mesh gets a collider over it. A hull (_COL_Hull{N}) is a convex MeshCollider, and
// a primitive when its mesh is one (CollisionHullShape): a BoxCollider for a box along its
// node's axes, a SphereCollider for a mesh around a sphere, a CapsuleCollider for a mesh around
// a capsule along one of the axes (the round ones only under a scale equal along the axes, which
// is how such a collider is scaled). A primitive needs the node at the root's placement: off it the node's offset may
// yet be baked into the mesh, which a mesh collider follows and a primitive would not. A hull without
// volume cannot be cooked convex and is reported. Any other collision mesh is a non-convex
// MeshCollider; all with Unity's default cooking options.
// The main collider, the one of greatest volume in the root's space (a closed mesh's own, else
// its bounds'), goes on the model root when its node sits at the root's placement
// (LodHierarchy.OffsetFromRoot), else stays on its node, where its mesh lies; the others stay
// on their nodes. Collision nodes lose their MeshRenderer and MeshFilter, and the main one,
// its collider on the root, is removed whole when nothing else is on it or under it. A model without
// collision nodes collides with one LOD level (the coarsest by default), whose renderers stay.
// A model whose root already has a MeshCollider or a solid primitive collider (a second run, or one set
// up by hand) keeps it as its main collider, with its surface read from its mesh's name as a
// part's; no node is moved onto the root. The collision nodes it does not stand for (a node added to the model since)
// get their colliders and surfaces on their nodes, as the ones that are not the main do. A MeshCollider on the root
// whose mesh is gone (another export took it out of the FBX) collides with nothing: it is no main collider, and it is
// removed once the model has its colliders.
//
// Each collider's object is given its surface through the surface binding (SurfaceBinding):
// from the part's name, else its materials (a collision node's own, read before its renderer
// goes, then those of its part's render nodes), else the model's name. A collider that already
// has its mesh keeps it (a hull's made convex when it is not), a hull that already collides as a
// primitive, its mesh gone, is read as one, and a binding that already has a surface keeps it, so a
// second run changes nothing.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.MeshLab
{
    internal sealed class ColliderStep : IPrepareStep
    {
        internal const string StepName = "Colliders";
        const string Check = "Collider";

        /// <summary>Unity's default for a new MeshCollider (cooking options 30).</summary>
        internal const MeshColliderCookingOptions DefaultCooking = MeshColliderCookingOptions.CookForFasterSimulation
            | MeshColliderCookingOptions.EnableMeshCleaning | MeshColliderCookingOptions.WeldColocatedVertices
            | MeshColliderCookingOptions.UseFastMidphase;

        readonly ISurfaceBinding binding;
        readonly MeshNaming.Vocabulary vocabulary;

        /// <param name="binding">Gives each collider its surface; none when null.</param>
        /// <param name="vocabulary">The surface rules names are read against; MeshNaming's default when null.</param>
        internal ColliderStep(ISurfaceBinding binding = null, MeshNaming.Vocabulary vocabulary = null)
        {
            this.binding = binding;
            this.vocabulary = vocabulary ?? MeshNaming.Vocabulary.Default;
        }

        /// <summary>The LOD level a model without collision nodes collides with; -1, or a level it lacks, for its coarsest.</summary>
        internal int FallbackLod { get; set; } = -1;

        /// <summary>Whether collision nodes are looked for under the whole root, not in its two first levels alone.</summary>
        internal bool AnyDepth { get; set; }

        public string Name => StepName;

        public string Purpose => "Adds a collider for each collision mesh (_COL), the largest on the root, and stops these meshes from being drawn. "
            + "A mesh named _COL becomes a Mesh Collider that is not convex. A hull (_COL_Hull0, _COL_Hull1…) is convex, and one shaped like "
            + "a box, a sphere or a capsule becomes that simple collider. Each collider can get its surface.";

        public string SkipReason(PrepareContext context) => context.Root == null ? context.NoRoot ?? "there is no hierarchy to change" : null;

        public void Plan(PrepareContext context, PrepareReport report) => Run(context, report, false);

        public void Apply(PrepareContext context, PrepareReport report) => Run(context, report, true);

        // One collider to give: the node whose mesh it collides with, and whether that node is a
        // collision node (its renderers go) or a render node of the fallback LOD level (they stay).
        sealed class Source
        {
            internal Transform node;
            internal Mesh mesh;
            internal bool collisionNode;
            internal double volume;
            /// <summary>A hull of a convex decomposition (<c>_COL_Hull{N}</c>): it collides as a convex shape.</summary>
            internal bool hull;
            /// <summary>A hull that already collides as this box, sphere or capsule, its mesh gone; <see cref="mesh"/> is null then.</summary>
            internal Collider primitive;
        }

        // What a source collides as.
        enum ColliderKind { Mesh, Convex, Box, Sphere, Capsule, Flat }

        readonly struct Shape
        {
            internal readonly ColliderKind kind;
            internal readonly Vector3 center, size;
            /// <summary>A sphere's and a capsule's radius; a capsule's height from tip to tip and its axis (0 x, 1 y, 2 z).</summary>
            internal readonly float radius, height;
            internal readonly int direction;

            internal Shape(ColliderKind kind, Vector3 center = default, Vector3 size = default, float radius = 0, float height = 0, int direction = 0)
            {
                this.kind = kind; this.center = center; this.size = size;
                this.radius = radius; this.height = height; this.direction = direction;
            }

            /// <summary>A convex shape: a hull's mesh or a primitive.</summary>
            internal bool Convex => kind == ColliderKind.Convex || kind == ColliderKind.Box || kind == ColliderKind.Sphere || kind == ColliderKind.Capsule;
        }

        void Run(PrepareContext context, PrepareReport report, bool apply)
        {
            var root = context.Root.transform;
            var parts = new PartMaterials(root);
            binding?.Begin();
            if (Collides(root))
            {
                KeepRootCollider(context, report, apply, parts);
                return;
            }
            var sources = Sources(root, report);
            if (sources.Count == 0) return;
            var main = sources.OrderByDescending(s => s.volume).First();
            if (binding?.Unavailable != null)
                report.Add(PrepareLevel.Unchanged, Subject(root, root), ComponentSurfaceBinding.Check, $"surfaces are not bound: {binding.Unavailable}");
            foreach (var source in sources) Prepare(context, report, apply, source, source == main, parts);
            RemoveEmpty(context, report, apply, root);
        }

        // A MeshCollider with a mesh, or a primitive that stops things (a trigger is no collider of the model's).
        static bool Collides(Transform node)
            => node.GetComponents<MeshCollider>().Any(c => c.sharedMesh != null) || Primitive(node) != null;

        // The root's MeshColliders whose mesh is gone. Last, when the root has its new collider: a component that needs one there keeps it.
        static void RemoveEmpty(PrepareContext context, PrepareReport report, bool apply, Transform root)
        {
            foreach (var collider in root.GetComponents<MeshCollider>().Where(c => c.sharedMesh == null).ToList())
            {
                report.Add(PrepareLevel.Changed, Subject(root, root), Check, "a MeshCollider without a mesh removed: it collided with nothing (its mesh is gone from the model, or it never had one)");
                if (apply) context.Destroy(collider);
            }
        }

        // The node's box, sphere or capsule that stops things.
        static Collider Primitive(Transform node)
            => node.GetComponents<Collider>().FirstOrDefault(c => !c.isTrigger && (c is BoxCollider || c is SphereCollider || c is CapsuleCollider));

        // A root with a collider: it is the main collider, whoever set it up, and gets its
        // surface, its mesh's name read as the part's. The collision nodes it does not stand for
        // (not its mesh, nor one of its mesh's name) collide on their own nodes.
        void KeepRootCollider(PrepareContext context, PrepareReport report, bool apply, PartMaterials parts)
        {
            var root = context.Root.transform;
            var colliders = root.GetComponents<MeshCollider>().Where(c => c.sharedMesh != null).ToList();
            var owned = colliders.Select(c => c.sharedMesh).ToList();
            string mesh = owned.Count > 0 ? $" ('{owned[0].name}')" : "";
            string kind = colliders.Count > 0 ? "MeshCollider" : Primitive(root).GetType().Name;
            report.Add(PrepareLevel.Unchanged, Subject(root, root), Check, $"the root already has a {kind}{mesh}: it stays the main collider");
            // A hull that went onto the root before hulls were made convex.
            foreach (var collider in colliders)
                if (!collider.convex && IsHull(collider.sharedMesh.name) && !IsFlat(collider.sharedMesh))
                    MakeConvex(context, report, apply, collider, Subject(root, root));
            bool bind = binding != null && binding.Unavailable == null;
            if (binding?.Unavailable != null)
                report.Add(PrepareLevel.Unchanged, Subject(root, root), ComponentSurfaceBinding.Check, $"surfaces are not bound: {binding.Unavailable}");
            if (bind)
            {
                string part = owned.Count > 0 && !string.IsNullOrEmpty(owned[0].name) ? owned[0].name : root.name;
                var (surface, origin) = SurfaceBinding.Resolve(part, parts.Of(part), context.Target.Name, vocabulary);
                binding.Bind(context, root.gameObject, surface, origin, Subject(root, root), report, apply);
            }
            // By the name alone only near the root: deep in a model another part can have the same.
            var near = MeshHygieneUtility.FindCollisionObjects(root);
            foreach (var source in CollisionSources(root.gameObject))
            {
                if (owned.Contains(source.mesh)) continue;
                var named = near.Contains(source.node.gameObject) ? owned.Find(m => m.name == source.mesh?.name || m.name == source.node.name) : null;
                if (named == null) Prepare(context, report, apply, source, false, parts);
                else if (!Collides(source.node))
                    report.Add(PrepareLevel.Warning, Subject(root, source.node), Check, $"no collider made: the root's MeshCollider has another mesh of the same name ('{named.name}') "
                        + "and is taken as this one's. To collide with this mesh, remove that MeshCollider and make the colliders again");
            }
            RemoveEmpty(context, report, apply, root);
        }

        // The collision nodes with a mesh, else one LOD level's render nodes; each with its volume.
        List<Source> Sources(Transform root, PrepareReport report)
        {
            var sources = CollisionSources(root.gameObject);
            if (sources.Count == 0)
            {
                sources = LodSources(root.gameObject, FallbackLod, out string level);
                if (sources.Count == 0)
                {
                    report.Add(PrepareLevel.Warning, Subject(root, root), Check, "no collision node and no LOD level with a mesh: nothing to collide with");
                    return sources;
                }
                report.Add(PrepareLevel.Unchanged, Subject(root, root), Check, $"no collision node: it collides with {level}");
            }
            foreach (var source in sources)
                source.volume = source.primitive != null ? PrimitiveVolume(root, source.node, source.primitive) : Volume(root, source.node, source.mesh);
            return sources;
        }

        void Prepare(PrepareContext context, PrepareReport report, bool apply, Source source, bool main, PartMaterials parts)
        {
            var root = context.Root.transform;
            string offset = main ? LodHierarchy.OffsetFromRoot(root, source.node) : null;
            // A hull that already collides as a primitive stays where it is: its mesh is gone.
            var host = main && offset == null && source.primitive == null ? root : source.node;
            string subject = Subject(root, source.node);
            // Read before the node or its renderer goes: the surface is its name's, its own materials' or its part's.
            bool bind = binding != null && binding.Unavailable == null;
            var (surface, origin) = bind
                ? SurfaceBinding.Resolve(source.node.name, MaterialNames(source, parts), context.Target.Name, vocabulary)
                : (null, null);
            string where = source.primitive != null ? "on its node" : Placement(main, offset, host == root);
            GiveCollider(context, report, apply, source, host, subject, where);
            if (host != source.node && source.collisionNode && OnlyCollides(source))
                RemoveNode(context, report, apply, source.node, subject);
            else
            {
                if (host != source.node) DropNodeCollider(context, report, apply, source, subject);
                else if (host != root) Activate(context, report, apply, source, subject);
                if (source.collisionNode) RemoveRenderers(context, report, apply, source.node, subject);
            }
            if (bind) binding.Bind(context, host.gameObject, surface, origin, Subject(root, host), report, apply);
        }

        static string Placement(bool main, string offset, bool onRoot)
        {
            if (onRoot) return "main, on the root";
            return main ? $"main, on its node: it sits off the root's placement ({offset})" : "on its node";
        }

        static void GiveCollider(PrepareContext context, PrepareReport report, bool apply, Source source, Transform host, string subject, string where)
        {
            if (source.primitive != null)
            {
                ReportKept(report, subject, source.primitive.enabled, $"{source.primitive.GetType().Name} ({where})");
                return;
            }
            var shape = ShapeOf(context.Root.transform, source);
            string mesh = source.mesh.name;
            if (shape.kind == ColliderKind.Flat)
                report.Add(PrepareLevel.Warning, subject, Check, $"'{mesh}' is named a hull and has no volume: no convex collider can be made of it, so it collides as a non-convex MeshCollider");
            bool convex = shape.Convex;
            var existing = host.GetComponents<MeshCollider>().FirstOrDefault(c => c.sharedMesh == source.mesh);
            if (existing != null)
            {
                ReportKept(report, subject, existing.enabled, $"MeshCollider ('{mesh}', {where})");
                if (convex && !existing.convex) MakeConvex(context, report, apply, existing, subject);
                return;
            }
            if (shape.kind == ColliderKind.Box)
            {
                GiveBox(context, report, apply, shape, host, subject, $"for '{mesh}' ({where})");
                return;
            }
            if (shape.kind == ColliderKind.Sphere)
            {
                GiveSphere(context, report, apply, shape, host, subject, $"for '{mesh}' ({where})");
                return;
            }
            if (shape.kind == ColliderKind.Capsule)
            {
                GiveCapsule(context, report, apply, shape, host, subject, $"for '{mesh}' ({where})");
                return;
            }
            report.Add(PrepareLevel.Changed, subject, Check, $"{(convex ? "convex " : "")}MeshCollider with '{mesh}' ({where})");
            if (!apply) return;
            var collider = context.AddComponent<MeshCollider>(host.gameObject);
            collider.sharedMesh = source.mesh;
            collider.convex = convex;
            collider.cookingOptions = DefaultCooking;
        }

        static void ReportKept(PrepareReport report, string subject, bool enabled, string collider)
        {
            if (enabled) report.Add(PrepareLevel.Unchanged, subject, Check, $"has its {collider}");
            else report.Add(PrepareLevel.Warning, subject, Check, $"has its {collider}, disabled: it does not collide");
        }

        static void GiveBox(PrepareContext context, PrepareReport report, bool apply, Shape shape, Transform host, string subject, string what)
        {
            var same = host.GetComponents<BoxCollider>().FirstOrDefault(b => !b.isTrigger && SameBox(b, shape));
            if (same != null)
            {
                ReportKept(report, subject, same.enabled, $"BoxCollider {what}");
                return;
            }
            report.Add(PrepareLevel.Changed, subject, Check, $"BoxCollider {Meters(shape.size.x)} × {Meters(shape.size.y)} × {Meters(shape.size.z)} {what}");
            if (!apply) return;
            var box = context.AddComponent<BoxCollider>(host.gameObject);
            box.center = shape.center;
            box.size = shape.size;
        }

        static string Meters(float length) => UiNumber.Of(length, "0.###");

        static bool SameBox(BoxCollider box, Shape shape)
        {
            float tolerance = Mathf.Max(shape.size.magnitude * 1e-4f, 1e-6f);
            return (box.center - shape.center).magnitude <= tolerance && (box.size - shape.size).magnitude <= tolerance;
        }

        static void GiveSphere(PrepareContext context, PrepareReport report, bool apply, Shape shape, Transform host, string subject, string what)
        {
            float tolerance = Mathf.Max(shape.radius * 1e-4f, 1e-6f);
            var same = host.GetComponents<SphereCollider>().FirstOrDefault(c => !c.isTrigger
                && (c.center - shape.center).magnitude <= tolerance && Mathf.Abs(c.radius - shape.radius) <= tolerance);
            if (same != null)
            {
                ReportKept(report, subject, same.enabled, $"SphereCollider {what}");
                return;
            }
            report.Add(PrepareLevel.Changed, subject, Check, $"SphereCollider of radius {Meters(shape.radius)} {what}");
            if (!apply) return;
            var sphere = context.AddComponent<SphereCollider>(host.gameObject);
            sphere.center = shape.center;
            sphere.radius = shape.radius;
        }

        static void GiveCapsule(PrepareContext context, PrepareReport report, bool apply, Shape shape, Transform host, string subject, string what)
        {
            float tolerance = Mathf.Max(shape.height * 1e-4f, 1e-6f);
            var same = host.GetComponents<CapsuleCollider>().FirstOrDefault(c => !c.isTrigger && c.direction == shape.direction
                && (c.center - shape.center).magnitude <= tolerance && Mathf.Abs(c.radius - shape.radius) <= tolerance
                && Mathf.Abs(c.height - shape.height) <= tolerance);
            if (same != null)
            {
                ReportKept(report, subject, same.enabled, $"CapsuleCollider {what}");
                return;
            }
            report.Add(PrepareLevel.Changed, subject, Check,
                $"CapsuleCollider of radius {Meters(shape.radius)} and height {Meters(shape.height)} along {"XYZ"[shape.direction]} {what}");
            if (!apply) return;
            var capsule = context.AddComponent<CapsuleCollider>(host.gameObject);
            capsule.center = shape.center;
            capsule.radius = shape.radius;
            capsule.height = shape.height;
            capsule.direction = shape.direction;
        }

        static void MakeConvex(PrepareContext context, PrepareReport report, bool apply, MeshCollider collider, string subject)
        {
            report.Add(PrepareLevel.Changed, subject, Check, $"its MeshCollider ('{collider.sharedMesh.name}') made convex: a hull collides as a convex shape");
            if (!apply) return;
            context.Record(collider, "Convex Collider");
            collider.convex = true;
            PrepareContext.Changed(collider);
        }

        // ── Shape ──

        static bool IsHull(string name) => MeshNaming.ParseTags(name).Hull >= 0;

        // A hull is a convex shape: a primitive where its mesh is one (a box along its node's axes,
        // a mesh around a sphere, a mesh around a capsule along an axis) and the node sits at the
        // root's placement (off it the offset may yet be baked into the mesh, which a mesh collider
        // follows and a primitive would not), a convex mesh otherwise, and neither when its points
        // enclose nothing. A round primitive is scaled by the largest of its object's axes, so it is
        // taken only under a scale equal along them. A mesh that cannot be read is taken as a hull.
        static Shape ShapeOf(Transform root, Source source)
        {
            if (!source.hull) return new Shape(ColliderKind.Mesh);
            if (!TryGeometry(source.mesh, out var points, out var triangles)) return new Shape(ColliderKind.Convex);
            if (!CollisionHullShape.HasVolume(points)) return new Shape(ColliderKind.Flat);
            if (LodHierarchy.OffsetFromRoot(root, source.node) != null) return new Shape(ColliderKind.Convex);
            if (CollisionHullShape.TryAxisBox(points, out var center, out var size))
                return new Shape(ColliderKind.Box, center, size);
            if (!EvenScale(source.node)) return new Shape(ColliderKind.Convex);
            if (CollisionHullShape.TrySphere(points, triangles, out center, out float radius))
                return new Shape(ColliderKind.Sphere, center, radius: radius);
            if (CollisionHullShape.TryAxisCapsule(points, triangles, out center, out radius, out float height, out int direction))
                return new Shape(ColliderKind.Capsule, center, radius: radius, height: height, direction: direction);
            return new Shape(ColliderKind.Convex);
        }

        // The object's scale in the world, the same along its three axes within a thousandth.
        static bool EvenScale(Transform node)
        {
            var scale = node.lossyScale;
            float x = Mathf.Abs(scale.x), y = Mathf.Abs(scale.y), z = Mathf.Abs(scale.z);
            float largest = Mathf.Max(x, Mathf.Max(y, z));
            return largest > 0 && largest - Mathf.Min(x, Mathf.Min(y, z)) <= largest * 1e-3f;
        }

        static bool IsFlat(Mesh mesh) => TryGeometry(mesh, out var points, out _) && !CollisionHullShape.HasVolume(points);

        /// <summary>The mesh's vertices and triangles; false when it cannot be read.</summary>
        static bool TryGeometry(Mesh mesh, out Vector3[] points, out int[] triangles)
        {
            points = Array.Empty<Vector3>();
            triangles = Array.Empty<int>();
            Mesh readable;
            bool copy;
            try { readable = MeshAccess.Readable(mesh, out copy); }
            catch (Exception) { return false; }
            try
            {
                points = readable.vertices;
                triangles = MeshValidation.Triangles(readable);
                return true;
            }
            finally { if (copy) Object.DestroyImmediate(readable); }
        }

        // The main collider on the root: the node's own collider over the same mesh would collide a second time.
        static void DropNodeCollider(PrepareContext context, PrepareReport report, bool apply, Source source, string subject)
        {
            var own = source.node.GetComponents<MeshCollider>().Where(c => c.sharedMesh == source.mesh).ToList();
            if (own.Count == 0) return;
            report.Add(PrepareLevel.Changed, subject, Check, "its own MeshCollider removed: the root's collides in its place");
            if (!apply) return;
            foreach (var collider in own) context.Destroy(collider);
        }

        // A collider on an inactive object does not collide. An inactive collision node is
        // switched on (it draws nothing once its renderers go); anything else is reported.
        static void Activate(PrepareContext context, PrepareReport report, bool apply, Source source, string subject)
        {
            var node = source.node.gameObject;
            if (node.activeInHierarchy) return;
            var parent = source.node.parent;
            if (!source.collisionNode || (parent != null && !parent.gameObject.activeInHierarchy))
            {
                report.Add(PrepareLevel.Warning, subject, Check, "its object is inactive (or under an inactive one), so the collider does not collide");
                return;
            }
            report.Add(PrepareLevel.Changed, subject, Check, "activated: an inactive object does not collide");
            if (!apply) return;
            context.Record(node, "Activate Collision");
            node.SetActive(true);
            PrepareContext.Changed(node);
        }

        // A collision node with nothing under it and nothing on it but its mesh, renderer and
        // colliders over that mesh: once the root collides in its place, nothing of it is left.
        static bool OnlyCollides(Source source)
        {
            if (source.node.childCount > 0) return false;
            return source.node.GetComponents<Component>().All(c => c is Transform || c is MeshRenderer || c is MeshFilter
                || (c is MeshCollider collider && collider.sharedMesh == source.mesh));
        }

        static void RemoveNode(PrepareContext context, PrepareReport report, bool apply, Transform node, string subject)
        {
            report.Add(PrepareLevel.Changed, subject, "Node", "removed: the root collides in its place, and nothing else is on it");
            if (!apply) return;
            LeaveLods(context, node);
            context.Destroy(node.gameObject);
        }

        static void RemoveRenderers(PrepareContext context, PrepareReport report, bool apply, Transform node, string subject)
        {
            var parts = new List<Component>();
            if (node.TryGetComponent(out MeshRenderer renderer)) parts.Add(renderer);
            if (node.TryGetComponent(out MeshFilter filter)) parts.Add(filter);
            if (parts.Count == 0) return;
            report.Add(PrepareLevel.Changed, subject, "Renderer", $"{string.Join(" and ", parts.Select(p => p.GetType().Name))} removed: a collision node is not drawn");
            if (!apply) return;
            LeaveLods(context, node);
            foreach (var part in parts) context.Destroy(part);
        }

        // Unity's import shows a collision mesh named after a level (Body_LOD0_…_COL) in the model's LOD group too: its
        // renderer is taken out of the group before it goes, which else keeps an empty entry in its place.
        static void LeaveLods(PrepareContext context, Transform node)
        {
            var gone = node.GetComponents<Renderer>();
            if (gone.Length == 0) return;
            foreach (var group in context.Root.GetComponentsInChildren<LODGroup>(true))
            {
                var levels = group.GetLODs();
                bool held = false;
                for (int i = 0; i < levels.Length; i++)
                {
                    var shown = levels[i].renderers;
                    if (shown == null || !shown.Any(gone.Contains)) continue;
                    levels[i].renderers = shown.Where(r => !gone.Contains(r)).ToArray();
                    held = true;
                }
                if (!held) continue;
                context.Record(group, "Collision out of LODs");
                group.SetLODs(levels);
                PrepareContext.Changed(group);
            }
        }

        // ── Sources ──

        /// <summary>
        /// Each collision node with a mesh: its own MeshCollider's, else its MeshFilter's (a
        /// container of hulls has none); and each hull without one that collides as a box, a
        /// sphere or a capsule, as an earlier run left it.
        /// </summary>
        List<Source> CollisionSources(GameObject root)
        {
            var sources = new List<Source>();
            var nodes = AnyDepth
                ? root.GetComponentsInChildren<Transform>(true).Where(t => t != root.transform && MeshNaming.IsCollision(t.name)).Select(t => t.gameObject).ToList()
                : MeshHygieneUtility.FindCollisionObjects(root.transform);
            foreach (var node in nodes)
            {
                bool hull = IsHull(node.name);
                var mesh = node.GetComponents<MeshCollider>().Select(c => c.sharedMesh).FirstOrDefault(m => m != null);
                if (mesh == null && node.TryGetComponent(out MeshFilter filter)) mesh = filter.sharedMesh;
                if (AnyDepth && mesh != null && CollidesAbove(root.transform, node.transform, mesh)) continue;
                var primitive = mesh == null && hull ? Primitive(node.transform) : null;
                if (mesh != null || primitive != null)
                    sources.Add(new Source { node = node.transform, mesh = mesh, primitive = primitive, collisionNode = true, hull = hull });
            }
            return sources;
        }

        // Deep in a model can stand an object with a collider of its own (a lamp in a street): the collision mesh under it
        // that this collider has collides already, and its node stays as it is. The root's collider is KeepRootCollider's.
        static bool CollidesAbove(Transform root, Transform node, Mesh mesh)
        {
            for (var over = node.parent; over != null && over != root; over = over.parent)
                if (over.GetComponents<MeshCollider>().Any(c => c.sharedMesh == mesh)) return true;
            return false;
        }

        /// <summary>
        /// The render nodes of one LOD level: the LODGroup's level <paramref name="lod"/>
        /// (its coarsest with a mesh when -1 or missing), or without a LODGroup the nodes
        /// named for that level (every render node when none is named for a level).
        /// </summary>
        static List<Source> LodSources(GameObject root, int lod, out string level)
        {
            var group = root.GetComponentInChildren<LODGroup>(true);
            var levels = new List<(int index, List<Transform> nodes)>();
            if (group != null)
            {
                var lods = group.GetLODs();
                for (int i = 0; i < lods.Length; ++i)
                    levels.Add((i, lods[i].renderers.Where(r => r is MeshRenderer).Select(r => r.transform).ToList()));
            }
            else
            {
                var nodes = root.GetComponentsInChildren<MeshRenderer>(true).Select(r => r.transform)
                    .Where(t => !MeshNaming.IsCollision(t.name)).ToList();
                levels.AddRange(nodes.GroupBy(t => MeshNaming.LodIndex(t.name)).OrderBy(g => g.Key).Select(g => (g.Key, g.ToList())));
            }
            var usable = levels.Select(l => (l.index, sources: l.nodes.Where(n => n != null && !MeshNaming.IsCollision(n.name))
                    .Select(n => (node: n, mesh: n.TryGetComponent(out MeshFilter f) ? f.sharedMesh : null))
                    .Where(s => s.mesh != null)
                    .Select(s => new Source { node = s.node, mesh = s.mesh }).ToList()))
                .Where(l => l.sources.Count > 0).ToList();
            if (usable.Count == 0) { level = null; return new List<Source>(); }
            var chosen = lod >= 0 && usable.Any(l => l.index == lod) ? usable.First(l => l.index == lod) : usable[usable.Count - 1];
            level = chosen.index < 0 ? "its render nodes" : $"LOD{chosen.index}";
            return chosen.sources;
        }

        // The part's materials: the node's own first; then, for a collision node, those of the
        // render nodes of its part (the same name once LOD and collision suffixes are off).
        static IEnumerable<string> MaterialNames(Source source, PartMaterials parts)
        {
            var own = Names(source.node.GetComponents<Renderer>());
            return source.collisionNode ? own.Concat(parts.Of(source.node.name)).Distinct() : own;
        }

        // The materials of the model's render nodes by the part each belongs to, in the hierarchy's order: read in one walk
        // over them the first time a name says no surface, not a walk per collision node.
        sealed class PartMaterials
        {
            readonly Transform root;
            Dictionary<string, List<string>> byPart;

            internal PartMaterials(Transform root) { this.root = root; }

            /// <summary>The materials of the part <paramref name="name"/> belongs to; nothing is read until they are asked for.</summary>
            internal IEnumerable<string> Of(string name)
            {
                byPart ??= Read();
                if (!byPart.TryGetValue(MeshNaming.GroupKey(name), out var materials)) yield break;
                foreach (string material in materials) yield return material;
            }

            Dictionary<string, List<string>> Read()
            {
                var parts = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var part in root.GetComponentsInChildren<Renderer>(true).Where(r => !MeshNaming.IsCollision(r.name))
                             .GroupBy(r => MeshNaming.GroupKey(r.name), StringComparer.OrdinalIgnoreCase))
                    parts.Add(part.Key, Names(part).ToList());
                return parts;
            }
        }

        static IEnumerable<string> Names(IEnumerable<Renderer> renderers)
            => renderers.SelectMany(r => r.sharedMaterials).Where(m => m != null).Select(m => m.name).Distinct();

        // ── Volume ──

        /// <summary>The mesh's volume in the root's space: a closed mesh's own, else its bounds'.</summary>
        internal static double Volume(Transform root, Transform node, Mesh mesh)
        {
            double scale = Math.Abs((root.worldToLocalMatrix * node.localToWorldMatrix).determinant);
            Mesh readable;
            bool copy;
            try { readable = MeshAccess.Readable(mesh, out copy); }
            catch (Exception) { return BoundsVolume(mesh.bounds) * scale; }
            try { return Volume(readable.vertices, MeshValidation.Triangles(readable), readable.bounds) * scale; }
            finally { if (copy) Object.DestroyImmediate(readable); }
        }

        /// <summary>
        /// A closed mesh's enclosed volume, else its bounds' volume. A closed shell that encloses
        /// next to nothing (a sheet doubled back on itself, its two sides facing apart) counts by its bounds.
        /// </summary>
        internal static double Volume(Vector3[] positions, int[] triangles, Bounds bounds)
        {
            double box = BoundsVolume(bounds);
            if (!MeshGeometry.IsClosed(positions, triangles)) return box;
            double enclosed = Math.Abs(MeshGeometry.SignedVolume(positions, triangles, positions[0]));
            return enclosed > 1e-6 * box ? enclosed : box;
        }

        static double BoundsVolume(Bounds bounds) => (double)bounds.size.x * bounds.size.y * bounds.size.z;

        static double PrimitiveVolume(Transform root, Transform node, Collider primitive)
        {
            double volume = 0;
            if (primitive is BoxCollider box) volume = (double)box.size.x * box.size.y * box.size.z;
            else if (primitive is SphereCollider sphere) volume = 4.0 / 3.0 * Math.PI * sphere.radius * sphere.radius * sphere.radius;
            else if (primitive is CapsuleCollider capsule)
            {
                double radius = capsule.radius, straight = Math.Max(0, capsule.height - radius * 2);
                volume = Math.PI * radius * radius * straight + 4.0 / 3.0 * Math.PI * radius * radius * radius;
            }
            return Math.Abs(volume * (root.worldToLocalMatrix * node.localToWorldMatrix).determinant);
        }

        static string Subject(Transform root, Transform node)
            => node == root ? $"'{root.name}'" : $"'{AnimationUtility.CalculateTransformPath(node, root)}'";
    }
}
