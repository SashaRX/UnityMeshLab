// ProbeSceneStructure.cs — what a scene's hierarchy says about its rooms, worked out from the names, the nesting and the
// contents of its objects, with no list written by hand and no name of one project in it. The scene is read once on the main
// thread into plain nodes (ProbeSceneStructureReader); everything here is plain data and may run anywhere.
//
// The reading goes by three things a level's hierarchy shows whatever its naming:
//   contents  a room holds its shell: walls, floors or a shell cast as one mesh, standing over most of its own footprint;
//   nesting   rooms stand side by side in space (their boxes hardly overlap), while the layers of one room (walls, props,
//             moving things) lie over each other. An object whose children stand side by side as rooms is a group of rooms;
//             an object whose children overlay each other is a room;
//   names     rooms beside each other usually share the start of their names (Area_, Room_): an object named like the rooms
//             beside it is taken as one of them even when its shell is filed elsewhere.
// The rooms the project's rules already name are kept as they are; the reading adds what the rules do not name and says what
// it found wrong (ProbeStructureProblem).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    // What a renderer's box looks like: a piece of a room's shell, or something standing in it.
    internal enum ProbeStructureShape : byte
    {
        Small,
        // Upright and thin: a wall panel.
        Wall,
        // Flat and wide: a floor or a ceiling.
        Slab,
        // Large in every direction: a shell cast as one mesh, a wall standing across the axes.
        Shell,
    }

    // One object of the hierarchy as the analysis reads it. A node's parent comes before it in the list.
    internal sealed class ProbeStructureNode
    {
        public string name = "";
        public int parent = -1;
        // Holds a renderer or a LOD group itself: what lies under it is the parts of one model, counted here and not read as
        // nodes of their own.
        public bool model;
        // Its own renderers (a model's: with those under it): all, by shape, and those baked into the lightmaps.
        public int renderers, walls, slabs, shells, baked;
        // Those the calculation takes as a room's walls and floors with no container to say so: baked, not all of glass, and at
        // least ProbeGeometrySnapshot.ShellMinSize long (ProbeGeometrySnapshot.OwnShells).
        public int ownShells;
        // The colliders that stop the player on it (a model's: with those under it); -1: not read (a node built by hand), taken
        // as holding one.
        public int colliders = -1;
        // The box around those colliders, and each one's box (empty: only the box around them is known).
        public bool hasColliderBounds;
        public Bounds colliderBounds;
        public List<Bounds> colliderBoxes = new List<Bounds>();
        // The floor its own slabs and shells stand over: the sum of their boxes' footprints, m².
        public float floor;
        // The box around its own renderers.
        public bool hasBounds;
        public Bounds bounds;
        // By the project's rules already: a room (the zone prefix, a Rooms area), open ground.
        public bool room, openGround, shellContainer;
    }

    // Why an object is a room.
    internal enum ProbeStructureReason : byte
    {
        // The project's rules name it.
        Named,
        // It holds a shell and the layers under it overlay each other.
        Contents,
        // It is named like the rooms beside it.
        FamilyName,
    }

    internal sealed class ProbeStructureRoom
    {
        public int node;
        public ProbeStructureReason reason;
        // The box it is calculated by (ProbeSceneCapture.ZoneBoxes): round its shell's containers, round all it holds with none.
        public Bounds bounds;
    }

    // What a container found under the rooms holds, by its contents.
    internal enum ProbeStructureContent : byte { Shell, Props, Moving }

    // A name the rooms' direct children repeat (StaticModules, Props): a layer of a room.
    internal sealed class ProbeStructureContainer
    {
        public string name;
        public int rooms, renderers;
        public ProbeStructureContent content;
    }

    internal enum ProbeStructureProblemKind : byte
    {
        // A room the rules name, or an object named like the rooms beside it, holds no mesh.
        EmptyRoom,
        // A room the rules name lies under another.
        NestedRoom,
        // Objects that read as rooms and that the rules do not name.
        Unnamed,
        // The shell of rooms is under no container the rules name: read by its large baked pieces (a note), or as furniture (a warning).
        ShellContainer,
        // Two rooms' boxes overlap.
        Overlap,
        // A room many times larger than the others.
        Huge,
        // Objects standing in a room's box and filed outside the room.
        Strays,
        // Rooms outside the calculation's volume.
        Volume,
        // Objects that read as rooms by a name or by their contents and are none: too small, or a part of a named room.
        NotRoom,
        // A room's box lies inside another room's box: the shared part is the inner room's.
        InsideBox,
    }

    internal enum ProbeStructureSeverity : byte { Note, Warning }

    internal sealed class ProbeStructureProblem
    {
        public ProbeStructureProblemKind kind;
        public ProbeStructureSeverity severity;
        // The objects it is about, for the Hierarchy.
        public List<int> nodes = new List<int>();
        public string text;
    }

    internal sealed class ProbeStructureSettings
    {
        // A renderer's box is large from this size on, and thin up to this one, m.
        public float Large = 2f, Thin = .6f;
        // A wall panel is at least this tall and this wide, m: a module of a kit is a metre wide.
        public float WallHeight = 1.8f, WallWide = .9f;
        // A floor or ceiling panel is at least this long and this wide, m.
        public float SlabWide = 1.5f, SlabNarrow = .9f;
        // A room holds at least this many pieces of shell, or one shell cast as one mesh.
        public int MinShellPieces = 3;
        // A room found by its contents holds a collider that stops the player: meshes with none to stand on or bump into (a
        // tree, a billboard, a background block) are scenery, however large. Rooms the rules name are kept either way.
        public bool NeedsCollider = true;
        // A found room with no collider of its own takes one filed beside it (a building's collision in a folder next to its
        // meshes): a collider under the folder this many levels over the room, standing in the room's box by this share of its
        // own. 0: its own colliders only. A room with fewer folders over it than this takes none: the scene is no folder.
        public int NeighbourColliderLevels = 1;
        public float NeighbourColliderShare = .5f;
        // A room's box is at least this wide and this tall, m.
        public float MinRoomSide = 1.5f, MinRoomHeight = 1.8f;
        // An object named like the rooms beside it is a room only when its box is a room's size too (MinRoomSide, MinRoomHeight):
        // a car or a fence filed among the rooms is no room. Off: the name alone makes it one.
        public bool FamilySize = true;
        // A found room this share of whose box lies in the rooms the rules name is a part of them (a facade, a layer filed beside
        // the room), no room of its own; and one whose box holds this share of a named room's box is their building (a Shell
        // round the Lobby and the Stairs), no room of its own either: a found room never doubles a room the rules name. 0: off.
        public float InsideNamed = .5f;
        // A found room many times larger than the others (HugeTimes) whose box holds the middles of this share of the other rooms
        // is the ground or the background around them, no room. 0: off.
        public float HugeHolds = .5f;
        // A found room is a place a player stands in under a roof: on at least this share of its columns (ProbeSceneStructureReader.PlayerSpace,
        // read through the colliders that stop the player) a player stands on a floor with room overhead and a roof within reach.
        // A car, a fence, a closed block, a roof alone, an office whose inside is filled by its collision are none. A found room of
        // one model (a car, a truck, a block of scenery; its LODs and parts counted once) takes the higher share: a shell cast as
        // one model is a room when a player stands in most of it. Rooms the rules name are kept either way; with no reading of the colliders (null), off.
        // On the Level_Plan replica: offices behind the level's perimeter colliders, fences, cars, a roof alone 0-1 %; passable ruins
        // 8 %; a truck of one model standing high over the ground 50 %; tents, garages, a cafe, the police shell 12-71 %.
        public float MinPlayerShare = .05f, OneMeshPlayerShare = .6f;
        // The player as that reading takes it (its height is MinRoomHeight), m; a roof stands within RoofReach over the head; a
        // box is read on columns at least PlayerColumnStep apart, at most PlayerColumns of them.
        public float PlayerRadius = .3f, RoofReach = 6f, PlayerColumnStep = 1f;
        public int PlayerColumns = 64;
        // The floors and shells of a room stand over at least this share of its footprint.
        public float FloorShare = .5f;
        // Two boxes stand apart when less than this share of one lies in the other.
        public float Separate = .3f;
        // Open ground: a child this many times wider than the rooms beside it that holds most of them.
        public float EnvelopeTimes = 4f;
        // Problems: two rooms overlap from this share of the smaller on; a room is huge from this many median footprints on.
        public float OverlapProblem = .5f, HugeTimes = 8f;
        // The names of the containers the project's rules read the shell from (ProbeSceneRules.architectureContainers).
        public List<string> ShellContainers = new List<string>();
        // An enabled volume can have no valid bounds: then nothing is calculated.
        public bool VolumeEnabled;
        // The calculation's volume (ProbeAreaKind.Volume): absent only if disabled and empty.
        public List<ProbeTurnedBox> Volume = new List<ProbeTurnedBox>();
        // The pairs and names a problem lists before "and N more".
        public int Listed = 6;
    }

    internal sealed class ProbeStructureReport
    {
        public List<ProbeStructureRoom> Rooms = new List<ProbeStructureRoom>();
        // Objects whose children are rooms: a level, a building, a floor.
        public List<int> Groups = new List<int>();
        // Open ground: named so by the rules, or found around the rooms.
        public List<int> OpenGround = new List<int>();
        // Objects with meshes under no room: single models and groups that read as no room.
        public List<int> Strays = new List<int>();
        // The start of a name most rooms share ("Area_"); empty: none.
        public string Prefix = "";
        public List<ProbeStructureContainer> Containers = new List<ProbeStructureContainer>();
        // Actual layer identities, not the possibly shared names used in the summary.
        public List<int> ShellNodes = new List<int>();
        // The models read as the shell one by one, of found rooms whose walls are filed with their props (ShellPieces): their
        // architecture, never what bounds the room, which stays the box round all it holds.
        public List<int> ShellPieces = new List<int>();
        public List<ProbeStructureProblem> Problems = new List<ProbeStructureProblem>();

        public int Named => Rooms.Count(room => room.reason == ProbeStructureReason.Named);
        public int Found => Rooms.Count - Named;
    }

    internal static class ProbeSceneStructure
    {
        // What a renderer's box looks like.
        public static ProbeStructureShape ShapeOf(Vector3 size, ProbeStructureSettings settings)
        {
            float wide = Mathf.Max(size.x, size.z), narrow = Mathf.Min(size.x, size.z);
            if (narrow >= settings.Large && size.y >= settings.Large)
                return ProbeStructureShape.Shell;
            if (size.y <= settings.Thin && wide >= settings.SlabWide && narrow >= settings.SlabNarrow)
                return ProbeStructureShape.Slab;
            if (size.y >= settings.WallHeight && wide >= settings.WallWide && narrow <= settings.Thin)
                return ProbeStructureShape.Wall;
            return ProbeStructureShape.Small;
        }

        // As long as a piece the calculation takes as a room's shell by itself (ProbeGeometrySnapshot.OwnShells).
        public static bool ShellSized(Bounds bounds) =>
            Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z)) >= ProbeGeometrySnapshot.ShellMinSize;

        // A renderer's box counted into its node. opaque: a part of it is no glass; glass is never a shell of its own.
        public static void AddRenderer(ProbeStructureNode node, Bounds bounds, bool baked, ProbeStructureSettings settings, bool opaque = true)
        {
            node.renderers++;
            if (baked)
            {
                node.baked++;
                if (opaque && ShellSized(bounds))
                    node.ownShells++;
            }
            switch (ShapeOf(bounds.size, settings))
            {
                case ProbeStructureShape.Wall: node.walls++; break;
                case ProbeStructureShape.Slab: node.slabs++; node.floor += bounds.size.x * bounds.size.z; break;
                case ProbeStructureShape.Shell: node.shells++; node.floor += bounds.size.x * bounds.size.z; break;
            }
            if (node.hasBounds)
                node.bounds.Encapsulate(bounds);
            else
                node.bounds = bounds;
            node.hasBounds = true;
        }

        // The start of a name that names its family: up to the first separator ("Area_" of Area_0_1), else the letters before
        // its number ("Room" of Room12); empty for a name with neither.
        public static string HeadOf(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            for (int i = 1; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '_' || c == ' ' || c == '-' || c == '.')
                    return i + 1 < name.Length ? name.Substring(0, i + 1) : "";
                if (char.IsDigit(c))
                    return char.IsLetter(name[0]) ? name.Substring(0, i) : "";
            }
            return "";
        }

        // A name without the number that tells it from its copies: "Props (2)", "Props_01" and "Props" are one.
        public static string Plain(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";
            int end = name.Length;
            while (end > 0 && (char.IsDigit(name[end - 1]) || name[end - 1] == '_' || name[end - 1] == ' ' || name[end - 1] == '-' || name[end - 1] == '.'
                    || name[end - 1] == '(' || name[end - 1] == ')'))
                end--;
            return end > 0 ? name.Substring(0, end) : name;
        }

        // The share of a's box that lies in b's.
        public static float ShareIn(Bounds a, Bounds b)
        {
            float volume = Volume(a.size);
            if (volume <= 0f)
                return 0f;
            var min = Vector3.Max(a.min, b.min);
            var max = Vector3.Min(a.max, b.max);
            if (max.x <= min.x || max.y <= min.y || max.z <= min.z)
                return 0f;
            return Volume(max - min) / volume;
        }

        // The share of a's box that lies in any of the boxes, each place counted once however many hold it.
        public static float ShareInAny(Bounds a, IEnumerable<Bounds> boxes)
        {
            float volume = Volume(a.size);
            if (volume <= 0f)
                return 0f;
            var clipped = new List<Bounds>();
            foreach (var b in boxes)
            {
                var min = Vector3.Max(a.min, b.min);
                var max = Vector3.Min(a.max, b.max);
                if (max.x > min.x && max.y > min.y && max.z > min.z)
                    clipped.Add(new Bounds((min + max) * .5f, max - min));
            }
            if (clipped.Count == 0)
                return 0f;
            if (clipped.Count == 1)
                return Volume(clipped[0].size) / volume;
            return (float)Math.Min(1.0, UnionVolume(clipped) / volume);
        }

        // The volume of the boxes' union, over the cells their faces cut space into.
        // Whether the share of a's box in any of the boxes reaches `share`. The union is measured only when the answer depends on
        // it: one box holding the share is enough, and boxes whose shares add up to less cannot hold it together.
        private static bool InsideAny(Bounds a, List<Bounds> boxes, float share)
        {
            float sum = 0f;
            foreach (var box in boxes)
            {
                float one = ShareIn(a, box);
                if (one >= share)
                    return true;
                sum += one;
            }
            return sum >= share && ShareInAny(a, boxes) >= share;
        }

        private static double UnionVolume(List<Bounds> boxes)
        {
            var xs = Cuts(boxes, 0);
            var ys = Cuts(boxes, 1);
            var zs = Cuts(boxes, 2);
            double covered = 0;
            for (int x = 0; x + 1 < xs.Count; x++)
            {
                for (int y = 0; y + 1 < ys.Count; y++)
                    covered += (double)(xs[x + 1] - xs[x]) * (ys[y + 1] - ys[y]) * CoveredAlongZ(boxes, (xs[x] + xs[x + 1]) * .5f, (ys[y] + ys[y + 1]) * .5f, zs);
            }
            return covered;
        }

        private static double CoveredAlongZ(List<Bounds> boxes, float x, float y, List<float> zs)
        {
            double length = 0;
            for (int z = 0; z + 1 < zs.Count; z++)
            {
                var middle = new Vector3(x, y, (zs[z] + zs[z + 1]) * .5f);
                if (boxes.Any(box => Inside(box, middle)))
                    length += zs[z + 1] - zs[z];
            }
            return length;
        }

        private static List<float> Cuts(List<Bounds> boxes, int axis)
        {
            var cuts = boxes.SelectMany(box => new[] { box.min[axis], box.max[axis] }).Distinct().ToList();
            cuts.Sort();
            return cuts;
        }

        private static bool Inside(Bounds box, Vector3 point) =>
            point.x > box.min.x && point.x < box.max.x && point.y > box.min.y && point.y < box.max.y && point.z > box.min.z && point.z < box.max.z;

        // The share of a collider's box that lies in the room's box. Along an axis where the collider is as flat
        // as a floor or a wall, it only has to stand within Flat of the room's extent; the other axes are shares as
        // in ShareIn, so a flat collider neither grows past the room nor loses half of itself on the room's face.
        public static float ColliderShareIn(Bounds collider, Bounds room)
        {
            const float Flat = .05f;
            float share = 1f;
            for (int axis = 0; axis < 3; axis++)
            {
                float min = collider.min[axis], max = collider.max[axis];
                float roomMin = room.min[axis], roomMax = room.max[axis];
                if (max - min <= Flat)
                {
                    float middle = (min + max) * .5f;
                    if (middle < roomMin - Flat || middle > roomMax + Flat)
                        return 0f;
                    continue;
                }
                float overlap = Mathf.Min(max, roomMax) - Mathf.Max(min, roomMin);
                if (overlap <= 0f)
                    return 0f;
                share *= overlap / (max - min);
            }
            return share;
        }

        private static float Volume(Vector3 size) => Mathf.Max(0f, size.x) * Mathf.Max(0f, size.y) * Mathf.Max(0f, size.z);

        private static float Footprint(Bounds bounds) => bounds.size.x * bounds.size.z;

        private static bool InXZ(Bounds box, Vector3 point) => point.x >= box.min.x && point.x <= box.max.x && point.z >= box.min.z && point.z <= box.max.z;

        // Everything under a node, itself included.
        private struct Total
        {
            public int renderers, walls, slabs, shells, baked, rooms;
            // Of the pieces filed under it and under no room inside it: all, those in the shell's containers, those the
            // calculation reads as its shell by themselves (ProbeStructureNode.ownShells), shells cast as one mesh.
            public int ownPieces, shellNamed, ownShells, ownWhole;
            // The models under it (a model is one however many LODs and parts it holds).
            public int models;
            // Colliders that stop the player; a node built by hand counts as one.
            public int colliders;
            public float floor;
            public bool hasBounds;
            public Bounds bounds;
            // Round what stands in the shell's containers under it, itself left out: props filed under a room may stand far from it.
            public bool hasShellBounds;
            public Bounds shellBounds;

            public int Pieces => walls + slabs + shells;

            // The box the calculation gives the room (ProbeSceneCapture.ZoneBoxes).
            public Bounds RoomBox => hasShellBounds ? shellBounds : bounds;
        }

        // playerShare: for a box, the share of its columns where a player stands under a roof (ProbeSceneStructureReader.PlayerSpace),
        // asked only for the found rooms; null: not read, no room dropped by it.
        public static ProbeStructureReport Analyse(IReadOnlyList<ProbeStructureNode> nodes, ProbeStructureSettings settings = null,
            Func<Bounds, float> playerShare = null)
        {
            settings = settings ?? new ProbeStructureSettings();
            var report = new ProbeStructureReport();
            int count = nodes.Count;
            if (count == 0)
                return report;

            var children = new List<int>[count];
            var roots = new List<int>();
            for (int i = 0; i < count; i++)
            {
                int parent = nodes[i].parent;
                if (parent >= i)
                    throw new ArgumentException("A node's parent comes before it in the list.", nameof(nodes));
                if (parent < 0)
                    roots.Add(i);
                else
                    (children[parent] ?? (children[parent] = new List<int>())).Add(i);
            }

            // Children before parents: the list has every parent before its children.
            var totals = new Total[count];
            for (int i = count - 1; i >= 0; i--)
            {
                var node = nodes[i];
                ref var total = ref totals[i];
                total.renderers += node.renderers;
                if (node.model)
                    total.models++;
                total.colliders += node.colliders < 0 ? 1 : node.colliders;
                total.walls += node.walls;
                total.slabs += node.slabs;
                total.shells += node.shells;
                total.baked += node.baked;
                total.ownPieces += node.walls + node.slabs + node.shells;
                total.ownShells += node.ownShells;
                total.ownWhole += node.shells;
                total.floor += node.floor;
                if (node.hasBounds)
                    Add(ref total, node.bounds);
                bool shellContainer = node.shellContainer || settings.ShellContainers != null
                    && settings.ShellContainers.Contains(node.name);
                if (shellContainer)
                    total.shellNamed = total.ownPieces;
                if (node.parent < 0)
                    continue;
                ref var up = ref totals[node.parent];
                up.renderers += total.renderers;
                up.models += total.models;
                up.colliders += total.colliders;
                up.walls += total.walls;
                up.slabs += total.slabs;
                up.shells += total.shells;
                up.baked += total.baked;
                up.floor += total.floor;
                up.rooms += total.rooms + (node.room ? 1 : 0);
                // A room inside a room keeps its walls to itself.
                if (!node.room)
                {
                    up.ownPieces += total.ownPieces;
                    up.shellNamed += total.shellNamed;
                    up.ownShells += total.ownShells;
                    up.ownWhole += total.ownWhole;
                }
                if (total.hasBounds)
                    Add(ref up, total.bounds);
                if (shellContainer && total.hasBounds)
                    AddShell(ref up, total.bounds);
                else if (total.hasShellBounds)
                    AddShell(ref up, total.shellBounds);
            }

            bool RoomLike(int i)
            {
                var total = totals[i];
                if (!total.hasBounds)
                    return false;
                var size = total.bounds.size;
                if (size.y < settings.MinRoomHeight || Mathf.Min(size.x, size.z) < settings.MinRoomSide)
                    return false;
                if (total.Pieces < settings.MinShellPieces && total.shells == 0)
                    return false;
                if (total.floor < settings.FloorShare * size.x * size.z)
                    return false;
                // Rooms the rules name, and what holds them, stand with or without a collider.
                return !settings.NeedsCollider || total.colliders > 0 || nodes[i].room || total.rooms > 0 || NeighbourCollider(i);
            }

            // Whether a collider filed outside the object, under the folder NeighbourColliderLevels over it, stands in its box.
            var withColliders = new List<int>();
            for (int i = 0; i < count; i++)
            {
                if (nodes[i].colliders > 0 && nodes[i].hasColliderBounds)
                    withColliders.Add(i);
            }
            var neighbourKnown = new Dictionary<int, bool>();
            bool NeighbourCollider(int i)
            {
                if (settings.NeighbourColliderLevels <= 0 || withColliders.Count == 0)
                    return false;
                if (neighbourKnown.TryGetValue(i, out bool known))
                    return known;
                int scope = i;
                for (int level = 0; level < settings.NeighbourColliderLevels && scope >= 0; level++)
                    scope = nodes[scope].parent;
                // Past the scene's root there is no folder to look in: the whole scene is not the room's neighbour.
                if (scope < 0)
                {
                    neighbourKnown[i] = false;
                    return false;
                }
                var box = totals[i].bounds;
                bool found = false;
                foreach (int other in withColliders)
                {
                    if (other == i || Under(other, i, nodes) || !Under(other, scope, nodes))
                        continue;
                    // Each collider on its own: one object may hold the collision of several rooms.
                    var boxes = nodes[other].colliderBoxes;
                    if (boxes.Count > 0 ? boxes.Any(collider => ColliderShareIn(collider, box) >= settings.NeighbourColliderShare)
                        : ColliderShareIn(nodes[other].colliderBounds, box) >= settings.NeighbourColliderShare)
                    {
                        found = true;
                        break;
                    }
                }
                neighbourKnown[i] = found;
                return found;
            }

            bool RoomSized(int i)
            {
                var size = totals[i].bounds.size;
                return size.y >= settings.MinRoomHeight && Mathf.Min(size.x, size.z) >= settings.MinRoomSide;
            }

            // Whether an object holds meshes and is no single model: a folder of the hierarchy.
            bool IsFolder(int i) => !nodes[i].model && totals[i].renderers > 0;

            // A group of rooms: it holds a room the rules name, or two of its folders read as rooms and stand apart.
            var group = new bool[count];
            var envelope = new bool[count];
            var holds = new bool[count];
            for (int i = count - 1; i >= 0; i--)
            {
                if (nodes[i].model || nodes[i].room || nodes[i].openGround || children[i] == null)
                    continue;
                var roomy = children[i].Where(child => IsFolder(child) && !nodes[child].openGround && RoomLike(child)).ToList();
                MarkEnvelopes(roomy, totals, envelope, settings);
                foreach (int child in roomy.Where(child => nodes[child].room || totals[child].rooms > 0 || holds[child]))
                    envelope[child] = false;
                if (totals[i].rooms > 0)
                    group[i] = true;
                else
                {
                    if (roomy.Count >= 2)
                    {
                        var apart = roomy.Where(child => !envelope[child]).ToList();
                        int separate = apart.Count(a => apart.All(b => a == b || ShareIn(totals[a].bounds, totals[b].bounds) < settings.Separate));
                        group[i] = separate >= 2;
                        if (!group[i])
                        {
                            foreach (int child in roomy)
                                envelope[child] = false;
                        }
                    }
                }
                holds[i] = group[i] || children[i].Any(child => holds[child]);
            }

            var roomOf = new Dictionary<int, ProbeStructureReason>();
            var strays = new HashSet<int>();
            var nested = new List<int>();
            // Folders read through to the room they hold: no rooms themselves, whatever they are named.
            var passed = new HashSet<int>();
            var stack = new Stack<int>(Enumerable.Reverse(roots));
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                var node = nodes[i];
                if (node.room)
                {
                    roomOf[i] = ProbeStructureReason.Named;
                    CollectNested(i, children, nodes, nested);
                    continue;
                }
                if (node.openGround || envelope[i])
                {
                    report.OpenGround.Add(i);
                    continue;
                }
                if (totals[i].renderers == 0 && totals[i].rooms == 0)
                    continue;
                if (node.model)
                {
                    strays.Add(i);
                    continue;
                }
                if (holds[i])
                {
                    if (group[i])
                        report.Groups.Add(i);
                    Push(stack, children[i]);
                    continue;
                }
                // A folder around one room and things that stand outside it (a level with its one building and its ground): the
                // room is the child. Alone, or with the rest inside it, the folder is the room: its layers overlay each other.
                if (Inner(i, children, totals, nodes, IsFolder, RoomLike) >= 0)
                {
                    passed.Add(i);
                    Push(stack, children[i]);
                    continue;
                }
                if (!RoomLike(i))
                {
                    strays.Add(i);
                    continue;
                }
                roomOf[i] = ProbeStructureReason.Contents;
            }

            // Named like the rooms beside it: a folder that read as no room among rooms that share the start of its name.
            var empty = new List<int>();
            var small = new List<int>();
            foreach (var siblings in report.Groups.Select(parent => children[parent]).Concat(new[] { roots }))
            {
                var heads = siblings.Where(roomOf.ContainsKey).Select(room => HeadOf(nodes[room].name)).Where(head => head.Length > 0)
                    .GroupBy(head => head, StringComparer.Ordinal).Where(family => family.Count() >= 2).Select(family => family.Key).ToList();
                if (heads.Count == 0)
                    continue;
                foreach (int sibling in siblings)
                {
                    var node = nodes[sibling];
                    if (roomOf.ContainsKey(sibling) || node.model || node.openGround || envelope[sibling] || holds[sibling] || passed.Contains(sibling)
                        || !heads.Any(head => node.name.StartsWith(head, StringComparison.Ordinal)))
                        continue;
                    if (totals[sibling].renderers == 0)
                    {
                        empty.Add(sibling);
                        continue;
                    }
                    if (settings.FamilySize && totals[sibling].hasBounds && !RoomSized(sibling))
                    {
                        small.Add(sibling);
                        continue;
                    }
                    roomOf[sibling] = ProbeStructureReason.FamilyName;
                    strays.Remove(sibling);
                }
            }

            var dropped = Drop(roomOf, totals, children, settings);
            foreach (int node in dropped.huge.Select(huge => huge.node).Concat(dropped.inside).Concat(dropped.around))
            {
                roomOf.Remove(node);
                strays.Add(node);
            }
            // After the huge and the inside are judged with them all: a car among the rooms still counts in the median footprint.
            var closed = Closed(roomOf, totals, children, settings, playerShare);
            foreach (var (node, _) in closed)
            {
                roomOf.Remove(node);
                strays.Add(node);
            }

            foreach (var pair in roomOf.OrderBy(pair => pair.Key))
                report.Rooms.Add(new ProbeStructureRoom { node = pair.Key, reason = pair.Value, bounds = totals[pair.Key].hasBounds ? totals[pair.Key].RoomBox : default });
            report.Strays.AddRange(strays.OrderBy(index => index));
            report.Prefix = PrefixOf(report.Rooms, nodes);
            report.Containers = Containers(report.Rooms, children, nodes, totals, report.ShellNodes, report.ShellPieces, settings);
            Problems(report, nodes, totals, children, nested, empty, settings);
            Dropped(report, nodes, small, dropped, settings);
            Closed(report, nodes, closed, settings);
            return report;
        }

        // The found rooms no player stands in under a roof: a car, a fence, a closed block. The rules' own rooms are never dropped.
        private static List<(int node, float share)> Closed(Dictionary<int, ProbeStructureReason> roomOf, Total[] totals, List<int>[] children,
            ProbeStructureSettings settings, Func<Bounds, float> playerShare)
        {
            var closed = new List<(int node, float share)>();
            if (playerShare == null)
                return closed;
            foreach (int room in roomOf.Keys.Where(room => roomOf[room] != ProbeStructureReason.Named && totals[room].hasBounds).OrderBy(room => room).ToList())
            {
                float share = playerShare(JudgedBox(room, totals, children, settings));
                // Not read (no collider anywhere near, a box out of the physics' reach): no verdict.
                if (float.IsNaN(share) || share < 0f)
                    continue;
                // One model, however many LODs or parts its renderers are (Codex, PR 881).
                float least = totals[room].models <= 1 ? settings.OneMeshPlayerShare : settings.MinPlayerShare;
                if (share < least)
                    closed.Add((room, share));
            }
            return closed;
        }

        private static void Closed(ProbeStructureReport report, IReadOnlyList<ProbeStructureNode> nodes, List<(int node, float share)> closed,
            ProbeStructureSettings settings)
        {
            if (closed.Count == 0)
                return;
            string listed = string.Join(", ", closed.Take(settings.Listed).Select(room => $"{nodes[room.node].name} ({Mathf.RoundToInt(room.share * 100f)}%)"));
            string more = closed.Count > settings.Listed ? $" and {closed.Count - settings.Listed} more" : "";
            report.Problems.Add(new ProbeStructureProblem
            {
                kind = ProbeStructureProblemKind.NotRoom, severity = ProbeStructureSeverity.Note, nodes = closed.Select(room => room.node).ToList(),
                text = $"No player stands in them under a roof, so not taken as rooms (a car, a fence, a closed building): {listed}{more}. "
                    + "The share is of the box's columns where a player fits on a floor with a roof over the head.",
            });
        }

        // The found rooms that are none: the ground or background around the rooms (huge, holding the others' middles), and
        // parts of the rooms the rules name (lying in their boxes). The rules' own rooms are never dropped.
        private static ((int node, int holds, int of)[] huge, List<int> inside, List<int> around) Drop(Dictionary<int, ProbeStructureReason> roomOf,
            Total[] totals, List<int>[] children, ProbeStructureSettings settings)
        {
            var boxed = roomOf.Keys.Where(room => totals[room].hasBounds).OrderBy(room => room).ToList();
            // Every room by the box of its shell: its props may stand far from it, and a room beside it is no part of it.
            var boxes = boxed.ToDictionary(room => room, room => JudgedBox(room, totals, children, settings));
            var holding = Holding(boxed, boxes, settings);
            // Dropping takes four rooms to judge by; a named room's exemption as the surroundings only the two inside it.
            var huge = boxed.Count < 4 ? Array.Empty<(int node, int holds, int of)>()
                : holding.Where(pair => roomOf[pair.node] != ProbeStructureReason.Named).ToArray();
            var inside = new List<int>();
            var around = new List<int>();
            if (settings.InsideNamed > 0f)
            {
                // A named room around all the others is their surroundings: what lies in it is no part of it.
                var named = boxed.Where(room => roomOf[room] == ProbeStructureReason.Named && holding.All(pair => pair.node != room))
                    .Select(room => boxes[room]).ToList();
                // Named boxes may overlap: the part of the room in any of them counts once.
                inside.AddRange(boxed.Where(room => roomOf[room] != ProbeStructureReason.Named && huge.All(pair => pair.node != room)
                    && InsideAny(boxes[room], named, settings.InsideNamed)));
                // A found room round a named one: the named room's building, the named rooms in it already calculated.
                around.AddRange(boxed.Where(room => roomOf[room] != ProbeStructureReason.Named && huge.All(pair => pair.node != room)
                    && !inside.Contains(room) && named.Any(box => ShareIn(box, boxes[room]) >= settings.InsideNamed)));
            }
            return (huge, inside, around);
        }

        // The rooms many times larger than the others whose boxes hold most of the others' middles: the ground or the
        // background around them, whether the rules name it or not.
        private static List<(int node, int holds, int of)> Holding(List<int> boxed, Dictionary<int, Bounds> boxes, ProbeStructureSettings settings)
        {
            var holding = new List<(int node, int holds, int of)>();
            if (settings.HugeHolds <= 0f || boxed.Count < 3)
                return holding;
            var areas = boxed.Select(room => Footprint(boxes[room])).OrderBy(area => area).ToList();
            float median = areas[areas.Count / 2];
            if (median <= 0f)
                return holding;
            foreach (int room in boxed)
            {
                var box = boxes[room];
                if (Footprint(box) < settings.HugeTimes * median)
                    continue;
                // In space, not over the footprint alone: a hall's box does not hold the rooms on the floors over it.
                int holds = boxed.Count(other => other != room && box.Contains(boxes[other].center));
                if (holds >= settings.HugeHolds * (boxed.Count - 1))
                    holding.Add((room, holds, boxed.Count - 1));
            }
            return holding;
        }

        private static void Dropped(ProbeStructureReport report, IReadOnlyList<ProbeStructureNode> nodes, List<int> small,
            ((int node, int holds, int of)[] huge, List<int> inside, List<int> around) dropped, ProbeStructureSettings settings)
        {
            string Names(IEnumerable<int> of)
            {
                var all = of.ToList();
                string listed = string.Join(", ", all.Take(settings.Listed).Select(index => nodes[index].name));
                return all.Count > settings.Listed ? $"{listed} and {all.Count - settings.Listed} more" : listed;
            }
            if (dropped.huge.Length > 0)
            {
                string listed = string.Join(", ", dropped.huge.Take(settings.Listed).Select(huge => $"{nodes[huge.node].name} (holds {huge.holds} of {huge.of})"));
                string more = dropped.huge.Length > settings.Listed ? $" and {dropped.huge.Length - settings.Listed} more" : "";
                report.Problems.Add(new ProbeStructureProblem
                {
                    kind = ProbeStructureProblemKind.Huge, severity = ProbeStructureSeverity.Warning, nodes = dropped.huge.Select(huge => huge.node).ToList(),
                    text = $"Read as the ground or background around the rooms, not as rooms: {listed}{more}. Their boxes hold most of the other rooms.",
                });
            }
            if (dropped.inside.Count > 0)
                report.Problems.Add(new ProbeStructureProblem
                {
                    kind = ProbeStructureProblemKind.NotRoom, severity = ProbeStructureSeverity.Note, nodes = dropped.inside.ToList(),
                    text = $"Lying in the rooms the rules name, so read as their parts, not as rooms: {Names(dropped.inside)}.",
                });
            if (dropped.around.Count > 0)
                report.Problems.Add(new ProbeStructureProblem
                {
                    kind = ProbeStructureProblemKind.NotRoom, severity = ProbeStructureSeverity.Note, nodes = dropped.around.ToList(),
                    text = $"Holding rooms the rules name, so read as their building, not as rooms (no room twice): {Names(dropped.around)}.",
                });
            if (small.Count > 0)
                report.Problems.Add(new ProbeStructureProblem
                {
                    kind = ProbeStructureProblemKind.NotRoom, severity = ProbeStructureSeverity.Note, nodes = small.ToList(),
                    text = $"Named like the rooms beside them but lower or narrower than a room, so not taken: {Names(small)}.",
                });
        }

        private static void Add(ref Total total, Bounds bounds)
        {
            if (total.hasBounds)
                total.bounds.Encapsulate(bounds);
            else
                total.bounds = bounds;
            total.hasBounds = true;
        }

        private static void AddShell(ref Total total, Bounds bounds)
        {
            if (total.hasShellBounds)
                total.shellBounds.Encapsulate(bounds);
            else
                total.shellBounds = bounds;
            total.hasShellBounds = true;
        }

        // Whether a layer of a room holds its walls and floors, by its contents.
        private static bool IsShellLayer(in Total total) => total.renderers > 0 && total.Pieces * 2 >= total.renderers;

        // The layers of a room read as its shell by their contents. They are the shell only where they hold most of the room's
        // walls and floors, stand over most of its footprint, or stand beside containers the rules name: the calculation bounds a room by its shell, and one
        // counter of a stall whose walls are filed with its props would be the whole room (Level_Plan's FairStall).
        private static List<int> ShellLayers(int room, Total[] totals, List<int>[] children, ProbeStructureSettings settings)
        {
            var layers = (children[room] ?? new List<int>()).Where(child => IsShellLayer(totals[child])).ToList();
            if (layers.Count == 0 || totals[room].shellNamed > 0 || layers.Sum(child => totals[child].Pieces) * 2 >= totals[room].Pieces)
                return layers;
            // Few pieces that stand round the room all the same: a facade cast as one mesh beside a dozen window parts.
            var around = new Total();
            foreach (int child in layers.Where(child => totals[child].hasBounds))
                Add(ref around, totals[child].bounds);
            return around.hasBounds && Footprint(around.bounds) >= settings.FloorShare * Footprint(totals[room].bounds) ? layers : new List<int>();
        }

        // The models under a room that are pieces of a shell themselves (a wall, a slab, a shell cast as one mesh, by their shape),
        // a room inside it left to itself. Not its box: one counter as large as a wall does not bound a room (ShellLayers).
        private static List<int> ShellPieces(int room, List<int>[] children, IReadOnlyList<ProbeStructureNode> nodes, Total[] totals)
        {
            var pieces = new List<int>();
            var stack = new Stack<int>(Enumerable.Reverse(children[room] ?? new List<int>()));
            while (stack.Count > 0)
            {
                int node = stack.Pop();
                if (nodes[node].room)
                    continue;
                if (nodes[node].model)
                {
                    // Baked into the lighting, every part of it: a piece that is not moves in play (a door's leaf), and a
                    // leaf read as a wall would never open for the light.
                    if (IsShellLayer(totals[node]) && totals[node].baked == totals[node].renderers)
                        pieces.Add(node);
                    continue;
                }
                Push(stack, children[node]);
            }
            pieces.Sort();
            return pieces;
        }

        // The box a room, named or found, is judged by: its shell's, the containers read as the shell by their
        // contents with those the rules name, so the found rooms are the same before and after the structure is taken.
        private static Bounds JudgedBox(int room, Total[] totals, List<int>[] children, ProbeStructureSettings settings)
        {
            var total = totals[room];
            foreach (int child in ShellLayers(room, totals, children, settings))
            {
                if (totals[child].hasBounds)
                    AddShell(ref total, totals[child].bounds);
            }
            return total.RoomBox;
        }

        private static void Push(Stack<int> stack, List<int> children)
        {
            if (children == null)
                return;
            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push(children[i]);
        }

        // Open ground among folders that read as rooms: one far wider than the rest that holds most of them.
        private static void MarkEnvelopes(List<int> roomy, Total[] totals, bool[] envelope, ProbeStructureSettings settings)
        {
            if (roomy.Count < 3)
                return;
            foreach (int candidate in roomy)
            {
                var others = roomy.Where(other => other != candidate).ToList();
                var footprints = others.Select(other => Footprint(totals[other].bounds)).OrderBy(area => area).ToList();
                float median = footprints[footprints.Count / 2];
                int inside = others.Count(other => InXZ(totals[candidate].bounds, totals[other].bounds.center));
                envelope[candidate] = Footprint(totals[candidate].bounds) >= settings.EnvelopeTimes * median && inside * 2 >= others.Count;
            }
        }

        // The one child of a folder that reads as a room while most of what else the folder holds stands outside it; -1: none.
        private static int Inner(int folder, List<int>[] children, Total[] totals, IReadOnlyList<ProbeStructureNode> nodes, Func<int, bool> isFolder,
            Func<int, bool> roomLike)
        {
            if (children[folder] == null || nodes[folder].renderers > 0)
                return -1;
            var roomy = children[folder].Where(child => !nodes[child].openGround && isFolder(child) && roomLike(child)).ToList();
            if (roomy.Count != 1)
                return -1;
            int inner = roomy[0];
            var rest = children[folder].Where(child => child != inner && totals[child].hasBounds).ToList();
            if (rest.Count == 0)
                return -1;
            var box = totals[inner].bounds;
            box.Expand(1f);
            int inside = rest.Count(child => !nodes[child].openGround && box.Contains(totals[child].bounds.center));
            return inside * 2 < rest.Count ? inner : -1;
        }

        private static void CollectNested(int room, List<int>[] children, IReadOnlyList<ProbeStructureNode> nodes, List<int> nested)
        {
            if (children[room] == null)
                return;
            var stack = new Stack<int>(children[room]);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                if (nodes[i].room)
                    nested.Add(i);
                if (children[i] != null)
                {
                    foreach (int child in children[i])
                        stack.Push(child);
                }
            }
        }

        // The start of a name most rooms share: at least two of them and three in five.
        private static string PrefixOf(List<ProbeStructureRoom> rooms, IReadOnlyList<ProbeStructureNode> nodes)
        {
            var family = rooms.Select(room => HeadOf(nodes[room.node].name)).Where(head => head.Length > 0).GroupBy(head => head, StringComparer.Ordinal)
                .OrderByDescending(heads => heads.Count()).ThenBy(heads => heads.Key, StringComparer.Ordinal).FirstOrDefault();
            return family != null && family.Count() >= 2 && family.Count() * 5 >= rooms.Count * 3 ? family.Key : "";
        }

        // The names the rooms' folders repeat, each by what it mostly holds.
        private static List<ProbeStructureContainer> Containers(List<ProbeStructureRoom> rooms, List<int>[] children, IReadOnlyList<ProbeStructureNode> nodes,
            Total[] totals, List<int> shellNodes, List<int> shellPieces, ProbeStructureSettings settings)
        {
            var found = new Dictionary<string, (int rooms, int renderers, int pieces, int baked)>(StringComparer.Ordinal);
            foreach (var room in rooms)
            {
                if (children[room.node] == null)
                    continue;
                var layers = children[room.node].Where(child => !nodes[child].model && totals[child].renderers > 0).GroupBy(child => Plain(nodes[child].name),
                    StringComparer.Ordinal);
                var shell = ShellLayers(room.node, totals, children, settings);
                shellNodes.AddRange(shell);
                // A found room whose walls are filed with its props (Level_Plan's FairStall: four stalls' walls, floors and roofs
                // among their crates in one StaticProps, 43 pieces of 89): no layer is its shell, its pieces are. With none the
                // calculation reads the room as all furniture, no wall to bound its air. They are its architecture only: its
                // box stays the one round all it holds, as it is judged.
                if (shell.Count == 0 && room.reason != ProbeStructureReason.Named && totals[room.node].shellNamed == 0)
                    shellPieces.AddRange(ShellPieces(room.node, children, nodes, totals));
                foreach (var layer in layers)
                {
                    found.TryGetValue(layer.Key, out var sum);
                    found[layer.Key] = (sum.rooms + 1, sum.renderers + layer.Sum(child => totals[child].renderers), sum.pieces + layer.Sum(child => totals[child].Pieces),
                        sum.baked + layer.Sum(child => totals[child].baked));
                }
            }
            int least = rooms.Count > 1 ? 2 : 1;
            return found.Where(pair => pair.Value.rooms >= least).OrderByDescending(pair => pair.Value.rooms).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new ProbeStructureContainer
                {
                    name = pair.Key, rooms = pair.Value.rooms, renderers = pair.Value.renderers,
                    content = pair.Value.pieces * 2 >= pair.Value.renderers ? ProbeStructureContent.Shell
                        : pair.Value.baked * 2 < pair.Value.renderers ? ProbeStructureContent.Moving : ProbeStructureContent.Props,
                }).ToList();
        }

        private static void Problems(ProbeStructureReport report, IReadOnlyList<ProbeStructureNode> nodes, Total[] totals, List<int>[] children, List<int> nested, List<int> empty,
            ProbeStructureSettings settings)
        {
            var rooms = report.Rooms;
            string Names(IEnumerable<int> of)
            {
                var all = of.ToList();
                string listed = string.Join(", ", all.Take(settings.Listed).Select(index => nodes[index].name));
                return all.Count > settings.Listed ? $"{listed} and {all.Count - settings.Listed} more" : listed;
            }
            void Report(ProbeStructureProblemKind kind, ProbeStructureSeverity severity, IEnumerable<int> of, string text) =>
                report.Problems.Add(new ProbeStructureProblem { kind = kind, severity = severity, nodes = of.ToList(), text = text });

            var hollow = rooms.Where(room => room.reason == ProbeStructureReason.Named && totals[room.node].renderers == 0).Select(room => room.node).Concat(empty).ToList();
            if (hollow.Count > 0)
                Report(ProbeStructureProblemKind.EmptyRoom, ProbeStructureSeverity.Note, hollow,
                    $"Named as rooms and holding no mesh, so not calculated: {Names(hollow)}.");

            if (nested.Count > 0)
                Report(ProbeStructureProblemKind.NestedRoom, ProbeStructureSeverity.Warning, nested,
                    $"Rooms inside other rooms: {Names(nested)}. What lies under the inner one is filed under it alone, and the outer room's box still covers it.");

            var unnamed = rooms.Where(room => room.reason != ProbeStructureReason.Named).Select(room => room.node).ToList();
            if (unnamed.Count > 0 && report.Named > 0)
                Report(ProbeStructureProblemKind.Unnamed, ProbeStructureSeverity.Warning, unnamed,
                    $"Read as rooms and not named by the rules: {Names(unnamed)}. Their probes come from Open Space only, unless a Rooms area takes them.");
            else if (report.Prefix.Length > 0)
            {
                var off = rooms.Where(room => !nodes[room.node].name.StartsWith(report.Prefix, StringComparison.Ordinal)).Select(room => room.node).ToList();
                if (off.Count > 0)
                    Report(ProbeStructureProblemKind.Unnamed, ProbeStructureSeverity.Note, off,
                        $"Most rooms are named {report.Prefix}…; these are not: {Names(off)}.");
            }

            ShellProblems(report, nodes, totals, children, settings);

            var boxed = rooms.Where(room => totals[room.node].hasBounds).ToList();
            var overlaps = new List<(int a, int b, float share)>();
            // A room whose box lies inside another's (a small room drawn in a large one's box): what stands in the inner box is the
            // inner room's (ProbeGeometrySnapshot.AreaSource, BakedProbeCheck.RoomAt), so the pair is noted, not warned of.
            var insideBoxes = new List<(int inner, int outer)>();
            for (int a = 0; a < boxed.Count && overlaps.Count < 200; a++)
            {
                for (int b = a + 1; b < boxed.Count && overlaps.Count < 200; b++)
                {
                    float share = Mathf.Max(ShareIn(boxed[a].bounds, boxed[b].bounds), ShareIn(boxed[b].bounds, boxed[a].bounds));
                    if (share < settings.OverlapProblem || Under(boxed[b].node, boxed[a].node, nodes))
                        continue;
                    if (ProbeGeometrySnapshot.HoldsInside(boxed[a].bounds, boxed[b].bounds))
                        insideBoxes.Add((boxed[b].node, boxed[a].node));
                    else if (ProbeGeometrySnapshot.HoldsInside(boxed[b].bounds, boxed[a].bounds))
                        insideBoxes.Add((boxed[a].node, boxed[b].node));
                    else
                        overlaps.Add((boxed[a].node, boxed[b].node, share));
                }
            }
            if (insideBoxes.Count > 0)
            {
                string pairs = string.Join(", ", insideBoxes.Take(settings.Listed).Select(pair => $"{nodes[pair.inner].name} in {nodes[pair.outer].name}"));
                string more = insideBoxes.Count > settings.Listed ? $" and {insideBoxes.Count - settings.Listed} more" : "";
                Report(ProbeStructureProblemKind.InsideBox, ProbeStructureSeverity.Note, insideBoxes.SelectMany(pair => new[] { pair.inner, pair.outer }).Distinct(),
                    $"Rooms whose box lies inside another room's box: {pairs}{more}. What stands in the inner box is the inner room's.");
            }
            if (overlaps.Count > 0)
            {
                string pairs = string.Join(", ", overlaps.OrderByDescending(pair => pair.share).Take(settings.Listed)
                    .Select(pair => $"{nodes[pair.a].name} and {nodes[pair.b].name} ({pair.share * 100f:0}%)"));
                string more = overlaps.Count > settings.Listed ? $" and {(overlaps.Count == 200 ? "at least " : "")}{overlaps.Count - settings.Listed} more" : "";
                Report(ProbeStructureProblemKind.Overlap, ProbeStructureSeverity.Warning, overlaps.SelectMany(pair => new[] { pair.a, pair.b }).Distinct(),
                    $"Rooms whose boxes overlap: {pairs}{more}. A probe in the shared part is filed by the box, so it may land in the wrong room.");
            }

            if (boxed.Count >= 4)
            {
                var areas = boxed.Select(room => Footprint(room.bounds)).OrderBy(area => area).ToList();
                float median = areas[areas.Count / 2];
                var huge = boxed.Where(room => median > 0f && Footprint(room.bounds) >= settings.HugeTimes * median).Select(room => room.node).ToList();
                if (huge.Count > 0)
                    Report(ProbeStructureProblemKind.Huge, ProbeStructureSeverity.Note, huge,
                        $"Many times larger than the other rooms: {Names(huge)}. Several rooms or open ground may be filed as one; its grid takes the longest.");
            }

            var inside = report.Strays.Where(stray => totals[stray].hasBounds && boxed.Any(room => room.bounds.Contains(totals[stray].bounds.center))).ToList();
            if (inside.Count > 0)
                Report(ProbeStructureProblemKind.Strays, ProbeStructureSeverity.Note, inside,
                    $"{Plural(inside.Count, "object stands", "objects stand")} in a room's box and filed outside the room: {Names(inside)}. "
                    + "A room's furniture and walls are read from under the room.");

            if (settings.VolumeEnabled || settings.Volume != null && settings.Volume.Count > 0)
            {
                var outside = boxed.Where(room => !(settings.Volume?.Any(box => box.Contains(room.bounds.center)) ?? false)).Select(room => room.node).ToList();
                if (outside.Count > 0)
                    Report(ProbeStructureProblemKind.Volume, ProbeStructureSeverity.Note, outside,
                        $"Outside the calculation's volume, so not calculated: {Names(outside)}.");
            }
        }

        // The rooms whose walls and floors stand under no container of the shell. The calculation takes a room's own large baked
        // pieces as its shell then (ProbeGeometrySnapshot.OwnShells): such rooms are noted. Only a room with none is warned of.
        private static void ShellProblems(ProbeStructureReport report, IReadOnlyList<ProbeStructureNode> nodes, Total[] totals, List<int>[] children,
            ProbeStructureSettings settings)
        {
            // As a room is known by its contents: a shelf as tall as a wall among a room's props is no shell of it.
            bool HoldsShell(int room) => totals[room].ownWhole > 0 || totals[room].ownPieces >= settings.MinShellPieces;
            var unfiled = report.Rooms.Select(room => room.node).Where(room => HoldsShell(room) && totals[room].shellNamed == 0).ToList();
            // Read too: a found room whose shell is its pieces filed with its props (ShellPieces).
            var pieces = new HashSet<int>(report.ShellPieces);
            bool Read(int room) => totals[room].ownShells > 0 || pieces.Any(piece => Under(piece, room, nodes));
            foreach (bool read in new[] { false, true })
            {
                var of = unfiled.Where(room => Read(room) == read).ToList();
                if (of.Count == 0)
                    continue;
                // Where these rooms' own walls and floors are, never what the other rooms keep theirs under.
                var under = of.SelectMany(room => children[room] ?? new List<int>()).Where(child => !nodes[child].room && totals[child].ownPieces > 0)
                    .GroupBy(child => nodes[child].name, StringComparer.Ordinal).OrderByDescending(named => named.Sum(child => totals[child].ownPieces))
                    .ThenBy(named => named.Key, StringComparer.Ordinal).Select(named => named.Key).ToList();
                string more = under.Count > settings.Listed ? $" and {under.Count - settings.Listed} more" : "";
                string seen = under.Count > 0 ? $" Pieces as large as a wall or a floor are under: {string.Join(", ", under.Take(settings.Listed))}{more}." : "";
                string rooms = string.Join(", ", of.Take(settings.Listed).Select(room => nodes[room].name))
                    + (of.Count > settings.Listed ? $" and {of.Count - settings.Listed} more" : "");
                report.Problems.Add(new ProbeStructureProblem
                {
                    kind = ProbeStructureProblemKind.ShellContainer, nodes = of,
                    severity = read ? ProbeStructureSeverity.Note : ProbeStructureSeverity.Warning,
                    text = $"{Plural(of.Count, "room has", "rooms have")} no shell container of the project's rules: {rooms}.{seen} "
                        + (read ? "The large baked ones of each room, or those of its pieces shaped as walls and floors where they are filed with its props, are read as its walls and floors."
                            : "None is baked, opaque and large enough to be read as a wall or a floor by itself, so corners and openings may not be found. "
                                + "Name the container in the project's rules, or take the rooms by structure: what holds walls and floors is then read as the shell."),
                });
            }
        }

        private static bool Under(int node, int ancestor, IReadOnlyList<ProbeStructureNode> nodes)
        {
            for (int current = nodes[node].parent; current >= 0; current = nodes[current].parent)
            {
                if (current == ancestor)
                    return true;
            }
            return false;
        }

        private static string Plural(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";
    }
}
