using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // What an area of a scene is to the probes.
    internal enum ProbeAreaKind
    {
        // Open ground: the open-space calculation takes its colliders, and a zone under it is no room.
        Street,
        // Rooms: an object holding zones names them as one group; an object holding none is a room itself.
        Rooms,
        // Left out: its objects are not read, and the open space puts no probe in its boxes.
        Exclude,
        // The calculation's volume: its boxes and the boxes around its objects. With one on, nothing outside them is calculated:
        // a room whose middle stands outside is not listed, and the open space ends at their sides.
        Volume,
    }

    // A volume of the scene: drawn by hand in world axes, or a found room's box saved as an area, turned along the room's
    // walls by yaw degrees about up (0 in a file from before: along the world's axes).
    [Serializable]
    internal sealed class ProbeAreaBox
    {
        public Vector3 center;
        public Vector3 size = new Vector3(10f, 6f, 10f);
        public float yaw;

        public ProbeTurnedBox Box => new ProbeTurnedBox(center, size, yaw);
        public Bounds Bounds => Box.Bounds;
    }

    // An object of the Hierarchy an area holds: by its id (it survives a rename and a move) and by its path, to say what is
    // missing when the id no longer finds it.
    [Serializable]
    internal sealed class ProbeAreaObject
    {
        public string id;
        public string path;
        // The object last found for it: looking an id up is slow (Unity searches the scene), and the tab resolves the areas
        // again after hierarchy changes. Not saved; a destroyed object compares equal to null and is looked up again.
        [NonSerialized] public Transform found;
    }

    // One area: objects picked in the Hierarchy, a rule that picks objects by name, tag or layer, and boxes. What it picks is
    // the union of the three.
    [Serializable]
    internal sealed class ProbeArea
    {
        public string name = "Area";
        public ProbeAreaKind kind;
        public bool enabled = true;
        public List<ProbeAreaObject> objects = new List<ProbeAreaObject>();
        // The rule: an object matches when it matches every field that is set. All empty: no rule.
        public string namePrefix = "";
        public string tag = "";
        public int layer = -1;
        public List<ProbeAreaBox> boxes = new List<ProbeAreaBox>();
        // A Rooms area only: it also takes every object the scene's structure reads as a room (ProbeSceneStructure) and the
        // project's rules do not name, read again whenever the areas are: no room is listed by hand.
        public bool structure;
        // Where an area the user did not make came from, in words; empty: made by the user.
        public string note = "";

        // What the area picked when a save of found rooms made it, as text (Picks): an area that picks something else now was
        // changed by hand. Empty: made by the user, or saved before this was kept.
        public string madeAs = "";

        public bool IsAsMade => madeAs.Length > 0 && madeAs == Picks();

        public void RememberAsMade() => madeAs = Picks();

        // What the area picks, as text: its switch, its objects, its rule and its boxes to the millimetre.
        private string Picks()
        {
            var words = new List<string> { enabled ? "on" : "off", structure ? "structure" : "", namePrefix, tag, layer.ToString(CultureInfo.InvariantCulture) };
            words.AddRange(objects.Select(item => item.id));
            foreach (var box in boxes)
                foreach (float value in new[] { box.center.x, box.center.y, box.center.z, box.size.x, box.size.y, box.size.z, box.yaw })
                    words.Add(value.ToString("0.000", CultureInfo.InvariantCulture));
            return Hash128.Compute(string.Join("|", words)).ToString();
        }

        // The area a calculation adds by itself (ProbeAreaSet.TakeStructureByDefault), with nothing changed in it since.
        public bool IsAsCalculationAdds => kind == ProbeAreaKind.Rooms && structure && !string.IsNullOrEmpty(note) && Picks() == new ProbeArea { structure = true }.Picks();

        public bool HasRule => !string.IsNullOrEmpty(namePrefix) || !string.IsNullOrEmpty(tag) || layer >= 0;

        public bool Matches(Transform transform)
        {
            if (!HasRule)
                return false;
            if (!string.IsNullOrEmpty(namePrefix) && !transform.name.StartsWith(namePrefix, StringComparison.Ordinal))
                return false;
            // By the string: CompareTag throws for a tag the project no longer defines.
            if (!string.IsNullOrEmpty(tag) && transform.gameObject.tag != tag)
                return false;
            return layer < 0 || transform.gameObject.layer == layer;
        }
    }

    // A scene's areas, kept in a file of the project per scene (Folder), committed with it: work done by hand that the team
    // shares and that outlives Library/. This computer's own (LocalFolder): whether it still has to tick the structure's rooms, and
    // a copy of the areas for when the project loses their file (ProbeAreasLost.cs).
    [Serializable]
    internal sealed partial class ProbeAreaSet
    {
        public string scenePath;
        public List<ProbeArea> areas = new List<ProbeArea>();
        // The Rooms area that reads the rooms from the scene's structure was put in once (TakeStructureByDefault): a scene's
        // areas saved before it was, or new ones, get it at their next calculation; switched off or deleted after that, it stays so.
        public bool structureByDefault;
        // The area put in by default and its rooms not ticked in the room list yet: the first calculation that starts in this
        // scene ticks those the player can stand in, by its read of where the player can be (a read cancelled, failed or
        // dropped, a start refused, another scene meanwhile, leave it to the next one).
        // This computer's own: the ticks are kept in its editor preferences.
        [NonSerialized] public bool structureTickPending;

        // The flag was cleared here but the file could not be written: the write is tried again, the rooms are not decided again.
        [NonSerialized] internal bool structureTickUnsaved;

        // The name of the Rooms area that reads the rooms from the structure.
        public const string StructureAreaName = "Rooms from the hierarchy";
        // The note of the area a calculation, or the tab's switch for these rooms, put in.
        public const string AddedByCalculation = "Reads which objects of the Hierarchy are rooms, by how they are nested and what they hold. Added once, by the "
            + "first calculation or by the switch Rooms from the hierarchy in step 2. Switch it off or delete it to leave those rooms to the open ground: "
            + "a calculation does not add it again.";
        // Changed on every edit, for whoever caches what the areas resolve to.
        [NonSerialized] public int version;
        // The file could not be read (held by another program): the first save sets it aside instead of overwriting it.
        [NonSerialized] private bool _keepOldFile;
        // The project's file as it was last read or written here, and when it was written then; null: there was none.
        [NonSerialized] private string _onDisk;
        [NonSerialized] private DateTime _writtenAt;

        // Where the project keeps the areas, a file per scene, for version control.
        public const string ProjectFolder = "ProjectSettings/MeshLab/ProbeAreas";
        public static string Folder => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ProjectFolder));

        // What is this computer's own; until 1.2.633 the areas themselves were kept here.
        public static string LocalFolder => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab/ProbeAreas"));

        // The rooms the structure reads and the rules do not name (a stall, a garage, a cafe) are calculated as rooms by default:
        // with no Rooms area reading the structure yet, one is added, once. An area already there is left as it is, on or off,
        // and one the user deleted is not put back. True when the set changed (the flag at least): save it.
        public bool TakeStructureByDefault()
        {
            if (structureByDefault)
                return false;
            structureByDefault = true;
            if (!areas.Any(area => area.kind == ProbeAreaKind.Rooms && area.structure))
            {
                areas.Add(new ProbeArea { kind = ProbeAreaKind.Rooms, name = StructureAreaName, structure = true, note = AddedByCalculation });
                structureTickPending = true;
            }
            return true;
        }

        // Whether TakeStructureByDefault would add the area at the next calculation.
        public bool StructureByDefaultPending =>
            !structureByDefault && !areas.Any(area => area.kind == ProbeAreaKind.Rooms && area.structure);

        public static ProbeAreaSet Load(string scenePath) => Load(Folder, LocalFolder, scenePath);

        internal static ProbeAreaSet Load(string folder, string scenePath) => Load(folder, LocalBeside(folder), scenePath);

        internal static ProbeAreaSet Load(string folder, string localFolder, string scenePath)
        {
            var set = new ProbeAreaSet { scenePath = scenePath };
            if (string.IsNullOrEmpty(scenePath))
                return set;
            string path = ProbeDraft.PathFor(folder, scenePath), old = ProbeDraft.PathFor(localFolder, scenePath);
            var read = set.ReadAreas(path, json => set._onDisk = Lines(json));
            set._keepOldFile = read == ProbeJsonRead.Unreadable;
            if (read == ProbeJsonRead.Read)
                set._writtenAt = File.GetLastWriteTimeUtc(path);
            else
                set._onDisk = null;
            set.structureTickPending = File.Exists(PendingPath(localFolder, scenePath));
            // A damaged file was set aside: what this computer still has is better than no areas.
            bool fromOld = (read == ProbeJsonRead.Missing || read == ProbeJsonRead.Damaged)
                && set.ReadAreas(old, json => set.structureTickPending |= JsonUtility.FromJson<OldFlags>(json).structureTickPending) == ProbeJsonRead.Read;
            set.Complete(scenePath);
            // An old file that holds nothing took no one's place.
            bool gone = read != ProbeJsonRead.Read && (!fromOld || set.Empty);
            bool fromOutside = !gone && set.ReplacesCopy(localFolder);
            if (fromOld)
                set.MoveIntoProject(folder, localFolder, old);
            else if (read == ProbeJsonRead.Read)
            {
                KeepOldBeside(old, path);
                set.KeepOwn(localFolder, set._onDisk);
            }
            // There, and not to be read now: whether its areas are lost shows when a save puts it aside.
            if (read == ProbeJsonRead.Unreadable)
                set._lossUnread = true;
            else
                set.FindLost(localFolder, gone, fromOutside);
            return set;
        }

        // One folder given for both: this computer's own part stands in a folder of its own in it.
        private static string LocalBeside(string folder) => Path.Combine(folder, "Local");

        // What a file from before the project kept the areas holds beside them.
        [Serializable]
        private sealed class OldFlags
        {
            public bool structureTickPending;
        }

        private ProbeJsonRead ReadAreas(string path, Action<string> also)
        {
            var read = ProbeJsonFile.Read(path, json =>
            {
                ProbeJsonFile.RequireArray(json, "areas");
                JsonUtility.FromJsonOverwrite(json, this);
                if (areas == null || areas.Contains(null))
                    throw new InvalidDataException("Invalid areas.");
                also(json);
            });
            if (read != ProbeJsonRead.Read)
                areas = new List<ProbeArea>();
            return read;
        }

        // The lists a file from before a field existed lacks.
        private void Complete(string path)
        {
            foreach (var area in areas)
            {
                area.objects ??= new List<ProbeAreaObject>();
                area.boxes ??= new List<ProbeAreaBox>();
                area.madeAs ??= "";
                area.objects.RemoveAll(item => item == null);
                area.boxes.RemoveAll(item => item == null);
            }
            scenePath = path;
        }

        // The areas a computer kept under Library/ go into the project the first time they are read. The old file stays under
        // another name; where the project cannot be written it stays as it is, and the next read tries again.
        private void MoveIntoProject(string folder, string localFolder, string old)
        {
            if (Empty)
                return;
            try
            {
                Write(folder, localFolder);
                PutAside(old, MovedEnding);
                UvtLog.Info($"Light probes: the areas of {scenePath} are now kept in {ProjectFolder}, for version control.");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"Light probes: the areas of {scenePath} are still in Library, since {ProjectFolder} could not be written: {error.Message}");
            }
        }

        // The project has the scene's areas already (a teammate committed theirs first): they are the ones used, and this
        // computer's own are kept and named, once.
        private static void KeepOldBeside(string old, string path)
        {
            try
            {
                if (!File.Exists(old))
                    return;
                string kept = PutAside(old, ".unused");
                UvtLog.Warn($"Light probes: the areas in {path} are used. Those drawn on this computer before are kept in {kept}.");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"Light probes: {old} is no longer used and could not be renamed: {error.Message}");
            }
        }

        private const string MovedEnding = ".moved";

        private static string PutAside(string path, string ending)
        {
            string kept = path + ending;
            if (File.Exists(kept))
                kept += "." + Guid.NewGuid().ToString("N");
            File.Move(path, kept);
            return kept;
        }

        public void Save() => Save(Folder, LocalFolder);

        // An edit made while the file is known to be held by another program: one try, the file is not waited for.
        internal void SaveNow()
        {
            version++;
            TryAgain(wait: false);
        }

        // A write that failed, once more.
        internal void TryAgain(bool wait) => Write(Folder, LocalFolder, evenEmpty: true, wait ? null : () => true);

        // An unsaved scene's areas live in memory only.
        internal void Save(string folder) => Save(folder, LocalBeside(folder));

        internal void Save(string folder, string localFolder)
        {
            version++;
            Write(folder, localFolder, evenEmpty: true);
        }

        // The files written with what the areas pick left as it is (version kept): a flag of the tab's, not an edit of the areas.
        public void SaveFlags() => Write(Folder, LocalFolder);

        internal void SaveFlags(string folder) => Write(folder, LocalBeside(folder));

        // Nothing of the user's or of a calculation's to keep: a scene without areas has no file.
        private bool Empty => areas.Count == 0 && !structureByDefault;

        // The scene's file was given another path: its areas go there, and one without areas gets no file for it.
        public void Follow(string path)
        {
            scenePath = path;
            version++;
            Write(Folder, LocalFolder);
        }

        // The project's file only when it changes: a calculation leaves nothing to commit where the areas are as they were.
        private void Write(string folder, string localFolder, bool evenEmpty = false, Func<bool> giveUp = null)
        {
            if (string.IsNullOrEmpty(scenePath))
                return;
            WritePending(PendingPath(localFolder, scenePath));
            string path = ProbeDraft.PathFor(folder, scenePath), text = JsonUtility.ToJson(this, true);
            if (_keepOldFile)
            {
                ProbeJsonFile.KeepAside(path);
                _keepOldFile = false;
            }
            string there = TextAt(path);
            if (there == null ? Empty && !evenEmpty : there == text)
            {
                Know(path, there);
                KeepOwn(localFolder, there);
                return;
            }
            // Changed since it was read here (an update from version control, another editor): kept before it is written over.
            if (there != null && there != _onDisk)
            {
                string kept = Path.Combine(localFolder, Path.GetFileName(path) + ReplacedEnding + "." + Guid.NewGuid().ToString("N"));
                ProbeJsonFile.Write(kept, there);
                UvtLog.Warn($"Light probes: {path} was changed outside this window and is written over by an edit made here. What it held is kept in {kept}.");
                // Kept once: a write that fails below is tried again.
                _onDisk = there;
            }
            ProbeJsonFile.Write(path, text, overwrite: true, giveUp);
            Know(path, text);
            KeepOwn(localFolder, text);
        }

        private void Know(string path, string text) => (_onDisk, _writtenAt) = (text, File.GetLastWriteTimeUtc(path));

        // The file being there is the flag.
        internal static string PendingPath(string localFolder, string scenePath) => ProbeDraft.PathFor(localFolder, scenePath) + ".pending";

        private void WritePending(string path)
        {
            bool marked = File.Exists(path);
            if (marked && !structureTickPending)
                File.Delete(path);
            else if (structureTickPending && !marked)
                ProbeJsonFile.Write(path, "The rooms read from the hierarchy are ticked by the next calculation of this scene.");
        }

        // Whether the project's file is another one than was last read or written here. Asked often: it is read only when its
        // time changed. False while it cannot be read.
        public bool ChangedOnDisk() => ChangedOnDisk(Folder);

        internal bool ChangedOnDisk(string folder)
        {
            if (string.IsNullOrEmpty(scenePath) || _keepOldFile)
                return false;
            string path = ProbeDraft.PathFor(folder, scenePath);
            try
            {
                // A file that is not there has a time of its own, long ago.
                if (File.GetLastWriteTimeUtc(path) == _writtenAt || !File.Exists(path) && _onDisk == null)
                    return false;
                string there = TextAt(path);
                if (there != _onDisk)
                    return true;
                Know(path, there);
                return false;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string TextAt(string path)
        {
            try { return Lines(File.ReadAllText(path)); }
            catch (Exception error) when (error is FileNotFoundException || error is DirectoryNotFoundException) { return null; }
        }

        // Version control may give the file Windows line ends: the same areas.
        private static string Lines(string text) => text.Replace("\r\n", "\n");

        public static ProbeAreaObject Reference(Transform transform) => new ProbeAreaObject
        {
            id = GlobalObjectId.GetGlobalObjectIdSlow(transform.gameObject).ToString(),
            path = ProbeSceneCapture.PathOf(transform),
        };

        // The object an entry names in the scene, by its id, else by its path; null when neither finds it.
        public static Transform Find(Scene scene, ProbeAreaObject item)
        {
            if (item.found != null && item.found.gameObject.scene == scene)
                return item.found;
            item.found = Look(scene, item);
            return item.found;
        }

        // By its path first, kept when the object there has the entry's id: looking an id up searches the whole scene (about
        // 200 ms an entry in a level), reading an object's id does not. Then by the id; the path's object when that finds none.
        private static Transform Look(Scene scene, ProbeAreaObject item)
        {
            var byPath = string.IsNullOrEmpty(item.path) ? null : FindByPath(scene, item.path);
            if (byPath != null && (string.IsNullOrEmpty(item.id) || GlobalObjectId.GetGlobalObjectIdSlow(byPath.gameObject).ToString() == item.id))
                return byPath;
            if (!string.IsNullOrEmpty(item.id) && GlobalObjectId.TryParse(item.id, out var id)
                && GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) is GameObject found && found.scene == scene)
                return found.transform;
            return byPath;
        }

        // Look for several entries in steps: each by its path a step, the ids of the objects the paths found read in one call,
        // the entries left looked up by their ids in one search of the scene. An entry two areas share is looked up once.
        private static IEnumerator<float> FindAll(Scene scene, List<ProbeAreaObject> items)
        {
            var wanted = items.Where(item => item.found == null || item.found.gameObject.scene != scene).Distinct().ToList();
            if (wanted.Count == 0)
                yield break;
            var byPath = new Transform[wanted.Count];
            for (int i = 0; i < wanted.Count; i++)
            {
                UiJob.Doing("an area's object found by its path");
                byPath[i] = string.IsNullOrEmpty(wanted[i].path) ? null : FindByPath(scene, wanted[i].path);
                yield return 0f;
            }
            yield return .5f;
            // From the paths' check to the cache, one step: nothing moves between them.
            UiJob.Doing("the areas' objects checked by their ids, with one search of the scene for those not at their paths");
            DropMoved(wanted, byPath);
            var verified = Verified(wanted, byPath);
            var byId = ById(wanted, verified);
            for (int i = 0; i < wanted.Count; i++)
            {
                var found = verified.Contains(i) ? null : FoundById(wanted[i], byId);
                wanted[i].found = found != null && found.scene == scene ? found.transform : byPath[i];
            }
            yield return 1f;
        }

        // The paths were read a step each: an object renamed or moved meanwhile is no longer at its entry's path. Dropped, the
        // entry is looked up again by the next read (the change marks this one out of date).
        private static void DropMoved(List<ProbeAreaObject> wanted, Transform[] byPath)
        {
            for (int i = 0; i < wanted.Count; i++)
            {
                if (byPath[i] != null && ProbeSceneCapture.PathOf(byPath[i]) != wanted[i].path)
                    byPath[i] = null;
            }
        }

        // The entries whose path's object is theirs: it has their id (read for them all in one call), or they keep none.
        private static HashSet<int> Verified(List<ProbeAreaObject> wanted, Transform[] byPath)
        {
            var verified = new HashSet<int>(Enumerable.Range(0, wanted.Count).Where(i => byPath[i] != null && string.IsNullOrEmpty(wanted[i].id)));
            var withIds = Enumerable.Range(0, wanted.Count).Where(i => byPath[i] != null && !string.IsNullOrEmpty(wanted[i].id)).ToList();
            if (withIds.Count == 0)
                return verified;
            var ids = new GlobalObjectId[withIds.Count];
            GlobalObjectId.GetGlobalObjectIdsSlow(withIds.Select(i => (UnityEngine.Object)byPath[i].gameObject).ToArray(), ids);
            verified.UnionWith(withIds.Where((entry, k) => ids[k].ToString() == wanted[entry].id));
            return verified;
        }

        // The objects of the entries left, by their ids, each id once, in one search of the scene.
        private static Dictionary<string, GameObject> ById(List<ProbeAreaObject> wanted, HashSet<int> verified)
        {
            var parsed = new Dictionary<string, GlobalObjectId>();
            for (int i = 0; i < wanted.Count; i++)
            {
                string key = wanted[i].id;
                if (!verified.Contains(i) && !string.IsNullOrEmpty(key) && !parsed.ContainsKey(key) && GlobalObjectId.TryParse(key, out var id))
                    parsed[key] = id;
            }
            var found = new Dictionary<string, GameObject>();
            if (parsed.Count == 0)
                return found;
            var keys = parsed.Keys.ToList();
            var objects = new UnityEngine.Object[keys.Count];
            GlobalObjectId.GlobalObjectIdentifiersToObjectsSlow(keys.Select(key => parsed[key]).ToArray(), objects);
            for (int k = 0; k < keys.Count; k++)
                found[keys[k]] = objects[k] as GameObject;
            return found;
        }

        private static GameObject FoundById(ProbeAreaObject item, Dictionary<string, GameObject> byId) =>
            !string.IsNullOrEmpty(item.id) && byId.TryGetValue(item.id, out var found) ? found : null;

        // The object at a Hierarchy path (ProbeSceneCapture.PathOf), the first of a name at each level; null when none is there.
        internal static Transform FindByPath(Scene scene, string path)
        {
            var names = path.Split('/');
            var current = scene.GetRootGameObjects().Select(root => root.transform).FirstOrDefault(root => root.name == names[0]);
            for (int i = 1; current != null && i < names.Length; i++)
                current = current.Cast<Transform>().FirstOrDefault(child => child.name == names[i]);
            return current;
        }

        // The box a Volume area's object gives: around its enabled renderers and colliders; for an object with none, around what
        // marks a place there (BoxOfMarks). False when neither has a length, a width and a height: a flat box takes no room.
        internal static bool VolumeBox(Transform transform, out Bounds box) =>
            BoxAround(transform, out box) && TakesRoom(box) || BoxOfMarks(transform, out box) && TakesRoom(box);

        // A turned flat mesh has a thickness of rounding, so a side counts from a centimetre.
        private const float LeastSide = .01f;

        private static bool TakesRoom(Bounds box) => Mathf.Min(box.size.x, box.size.y, box.size.z) >= LeastSide;

        // The box around the marks of a place under an object: the meshes and box colliders switched off (Magic Light Probes keeps
        // its volume as a cube with its renderer off), by the component or with their object, and the boxes of reflection probes.
        // From their own numbers: Unity gives no bounds for what is switched off. A probe group is no mark: its probes hang over
        // the floor, and a box around them would leave the floor out.
        private static bool BoxOfMarks(Transform transform, out Bounds box)
        {
            var marks = transform.GetComponentsInChildren<MeshFilter>(true).Where(filter => filter.sharedMesh != null && filter.TryGetComponent<MeshRenderer>(out _))
                .Select(filter => BoxOf(filter.transform.localToWorldMatrix, filter.sharedMesh.bounds))
                .Concat(transform.GetComponentsInChildren<BoxCollider>(true)
                    .Select(collider => BoxOf(collider.transform.localToWorldMatrix, new Bounds(collider.center, collider.size))))
                // A reflection probe's box neither turns nor grows with its object.
                .Concat(transform.GetComponentsInChildren<ReflectionProbe>(true).Select(probe => new Bounds(probe.transform.position + probe.center, probe.size)));
            box = default;
            bool any = false;
            foreach (var mark in marks)
            {
                if (any)
                    box.Encapsulate(mark);
                else
                    box = mark;
                any = true;
            }
            return any;
        }

        // The box along the world's axes around a box in an object's own frame.
        private static Bounds BoxOf(Matrix4x4 toWorld, Bounds local)
        {
            var box = new Bounds(toWorld.MultiplyPoint3x4(local.center), Vector3.zero);
            for (int corner = 0; corner < 8; corner++)
            {
                var side = new Vector3((corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f);
                box.Encapsulate(toWorld.MultiplyPoint3x4(local.center + Vector3.Scale(side, local.extents)));
            }
            return box;
        }

        // The box around an object's enabled renderers and colliders, with what lies under it; false when it has none.
        internal static bool BoxAround(Transform transform, out Bounds box)
        {
            box = default;
            bool any = false;
            foreach (var renderer in transform.GetComponentsInChildren<Renderer>(false))
            {
                if (renderer.enabled)
                    Take(renderer.bounds, ref box, ref any);
            }
            foreach (var collider in transform.GetComponentsInChildren<Collider>(false))
            {
                if (collider.enabled)
                    Take(collider.bounds, ref box, ref any);
            }
            return any;

            void Take(Bounds bounds, ref Bounds around, ref bool has)
            {
                if (has)
                    around.Encapsulate(bounds);
                else
                    around = bounds;
                has = true;
            }
        }

        // What the enabled areas pick in the scene now. structure: false leaves out the rooms an area reads from the scene's
        // structure, for the reading that shows which rooms the rules and the areas name without it. In one call: Resolving's
        // steps run to their end.
        public ProbeAreaScope Resolve(Scene scene, bool structure = true)
        {
            ProbeAreaScope scope = null;
            ProbeSceneStructureReader.RunToEnd(Resolving(scene, structure, false, read => scope = read));
            return scope;
        }

        // The scene's objects a step of the rules' walk asks about.
        private const int RuleStep = 256;

        // What Resolve reads, in the short steps of a job's sliced stage: an area's object a step, the scene's objects a few
        // hundred a step for the rules, then the structure (an object a step, its analysis on a worker with onWorker, the
        // player's space a box a step). The areas are taken as they are when it starts; an object destroyed between two steps
        // is passed over. take gets the scope at the end, on the main thread.
        public IEnumerator<float> Resolving(Scene scene, bool structure, bool onWorker, Action<ProbeAreaScope> take)
        {
            var scope = new ProbeAreaScope();
            var enabled = areas.Where(area => area.enabled).ToList();
            if (enabled.Count == 0 || !scene.IsValid() || !scene.isLoaded)
            {
                take(scope);
                yield break;
            }
            scope.VolumeNames.AddRange(enabled.Where(area => area.kind == ProbeAreaKind.Volume).Select(area => area.name));
            scope.VolumeEnabled = scope.VolumeNames.Count > 0;
            bool readsStructure = structure && enabled.Any(area => area.structure && area.kind == ProbeAreaKind.Rooms);
            float rulesShare = readsStructure ? .3f : 1f;
            var listed = enabled.Select(area => (area, objects: area.objects.ToList())).ToList();
            using (var finding = FindAll(scene, listed.SelectMany(entry => entry.objects).ToList()))
            {
                while (finding.MoveNext())
                    yield return 0f;
            }
            foreach (var (area, objects) in listed)
                Pick(scene, area, objects, scope);
            using (var walk = RuleSteps(scene, enabled.Where(area => area.HasRule).ToList(), scope))
            {
                while (walk.MoveNext())
                    yield return rulesShare * walk.Current;
            }
            // The volume's objects by the boxes around them.
            foreach (var picked in scope.Volumes.ToList())
            {
                UiJob.Doing("the box around a volume area's object");
                if (picked != null && VolumeBox(picked, out var box))
                    scope.VolumeBoxes.Add(box);
                yield return rulesShare;
            }
            // The rooms the structure reads, over the rules with every area above: what a rule or a street already takes stays.
            if (readsStructure)
            {
                // Disposed with this iterator: a job's Cancel reaches the analysis's worker wait.
                using (var steps = StructureSteps(scene, scope, onWorker))
                {
                    while (steps.MoveNext())
                        yield return rulesShare + (1f - rulesShare) * steps.Current;
                }
            }
            take(scope);
        }

        // An area's objects (looked up already) and boxes into the scope; what the scene no longer has into Missing.
        private static void Pick(Scene scene, ProbeArea area, List<ProbeAreaObject> objects, ProbeAreaScope scope)
        {
            var picked = scope.Of(area.kind);
            foreach (var item in objects)
            {
                var found = item.found != null && item.found.gameObject.scene == scene ? item.found : null;
                if (found != null)
                    picked.Add(found);
                else
                    scope.Missing.Add($"{area.name}: {item.path}");
            }
            scope.BoxesOf(area.kind).AddRange(area.boxes.Select(box => box.Box));
        }

        private const string RulesAsked = "the areas' rules asked of the scene's objects";

        // The rules' walk over the scene, a few hundred objects a step.
        private static IEnumerator<float> RuleSteps(Scene scene, List<ProbeArea> ruled, ProbeAreaScope scope)
        {
            // No area with a rule: the scene is not walked.
            if (ruled.Count == 0)
                yield break;
            var roots = scene.GetRootGameObjects();
            for (int index = 0; index < roots.Length; index++)
            {
                if (roots[index] == null)
                    continue;
                UiJob.Doing("listing the objects of a root for the areas' rules");
                var transforms = roots[index].GetComponentsInChildren<Transform>(true);
                yield return index / (float)roots.Length;
                UiJob.Doing(RulesAsked);
                for (int i = 0; i < transforms.Length; i++)
                {
                    if (transforms[i] != null)
                        PickByRules(transforms[i], ruled, scope);
                    if (i % RuleStep != RuleStep - 1)
                        continue;
                    yield return (index + i / (float)transforms.Length) / roots.Length;
                    UiJob.Doing(RulesAsked);
                }
                yield return (index + 1f) / roots.Length;
            }
        }

        // The highest match only of each ruled area: what lies under it is picked with it.
        private static void PickByRules(Transform transform, List<ProbeArea> ruled, ProbeAreaScope scope)
        {
            foreach (var area in ruled)
            {
                if (area.Matches(transform) && !Under(transform.parent, area))
                    scope.Of(area.kind).Add(transform);
            }
        }

        private static bool Under(Transform parent, ProbeArea area)
        {
            for (; parent != null; parent = parent.parent)
            {
                if (area.Matches(parent))
                    return true;
            }
            return false;
        }

        // The structure's rooms and shell into the scope: the scene read an object a step, the analysis between its passes.
        private static IEnumerator<float> StructureSteps(Scene scene, ProbeAreaScope scope, bool onWorker)
        {
            var rules = ProbeSceneRules.Project.WithAreas(scope);
            var reading = new ProbeSceneStructureReading(scene, rules);
            using (var read = reading.Steps())
            {
                while (true)
                {
                    UiJob.Doing("an object of the hierarchy read for the structure");
                    if (!read.MoveNext())
                        break;
                    yield return .5f * read.Current;
                }
            }
            var settings = ProbeSceneStructureReader.SettingsFor(rules);
            UiJob.Doing("the physics synced with the scene for the player's space");
            var player = ProbeSceneStructureReader.PlayerSpace(scene, rules, settings);
            yield return .5f;
            ProbeStructureReport report = null;
            using (var analyse = ProbeSceneStructureReader.AnalyseSteps(reading.Result.Nodes, settings, player, onWorker, analysed => report = analysed))
            {
                while (analyse.MoveNext())
                    yield return .5f + .5f * analyse.Current;
            }
            var objects = reading.Result.Objects;
            foreach (var room in report.Rooms)
            {
                if (room.reason != ProbeStructureReason.Named && objects[room.node] != null)
                {
                    scope.Rooms.Add(objects[room.node]);
                    scope.StructureRooms.Add(objects[room.node]);
                }
            }
            // What the rooms keep their walls and floors under, by its contents: read as the shell whatever it is named.
            foreach (int node in report.ShellNodes)
            {
                if (objects[node] != null)
                    scope.ShellObjects.Add(objects[node]);
            }
            foreach (int node in report.ShellPieces)
            {
                if (objects[node] != null)
                    scope.ShellPieces.Add(objects[node]);
            }
        }
    }

    // A scene's areas as objects and boxes for one run: read on the main thread, asked of on the main thread.
    internal sealed class ProbeAreaScope
    {
        public HashSet<Transform> Streets { get; } = new HashSet<Transform>();
        public HashSet<Transform> Rooms { get; } = new HashSet<Transform>();
        public HashSet<Transform> Excluded { get; } = new HashSet<Transform>();
        // The objects of the Volume areas; their boxes are among VolumeBoxes.
        public HashSet<Transform> Volumes { get; } = new HashSet<Transform>();
        // Boxes may be turned about up (ProbeTurnedBox): a found room at a slant saved as an area keeps its turn.
        public List<ProbeTurnedBox> StreetBoxes { get; } = new List<ProbeTurnedBox>();
        public List<ProbeTurnedBox> RoomBoxes { get; } = new List<ProbeTurnedBox>();
        public List<ProbeTurnedBox> ExcludedBoxes { get; } = new List<ProbeTurnedBox>();
        // The calculation's volume: empty, the whole scene.
        public List<ProbeTurnedBox> VolumeBoxes { get; } = new List<ProbeTurnedBox>();
        // An enabled but empty volume is an empty calculation, not an unrestricted scene.
        public bool VolumeEnabled { get; set; }
        // The enabled Volume areas by name.
        public List<string> VolumeNames { get; } = new List<string>();
        // Exact containers inferred from their geometry, not all scene objects sharing a name.
        public HashSet<Transform> ShellObjects { get; } = new HashSet<Transform>();
        // Models read as a room's shell one by one where its walls are filed with its props (ProbeStructureReport.ShellPieces):
        // architecture, but not what bounds the room (ProbeSceneRules.BoundsRoom).
        public HashSet<Transform> ShellPieces { get; } = new HashSet<Transform>();
        // The rooms among Rooms that only the structure reads (no rule, no area's object or name): the first calculation that
        // knows where the player can be ticks those the player can stand in.
        public HashSet<Transform> StructureRooms { get; } = new HashSet<Transform>();
        // The rooms among StructureRooms the calculation leaves to the open space: their boxes keep no probe of it out
        // (ProbeOutdoorScope), so a room nobody calculates is not left with none. Set for one run.
        public HashSet<Transform> OpenRooms { get; } = new HashSet<Transform>();
        // Objects an area names that the scene no longer has, as "area: path".
        public List<string> Missing { get; } = new List<string>();

        // A copy whose sets and lists are its own: a variant of a scope read once, with no second reading of the scene.
        public ProbeAreaScope Copy()
        {
            var copy = new ProbeAreaScope { VolumeEnabled = VolumeEnabled, StreetsMakeRegion = StreetsMakeRegion };
            copy.Streets.UnionWith(Streets);
            copy.Rooms.UnionWith(Rooms);
            copy.Excluded.UnionWith(Excluded);
            copy.Volumes.UnionWith(Volumes);
            copy.StreetBoxes.AddRange(StreetBoxes);
            copy.RoomBoxes.AddRange(RoomBoxes);
            copy.ExcludedBoxes.AddRange(ExcludedBoxes);
            copy.VolumeBoxes.AddRange(VolumeBoxes);
            copy.VolumeNames.AddRange(VolumeNames);
            copy.ShellObjects.UnionWith(ShellObjects);
            copy.ShellPieces.UnionWith(ShellPieces);
            copy.StructureRooms.UnionWith(StructureRooms);
            copy.OpenRooms.UnionWith(OpenRooms);
            copy.Missing.AddRange(Missing);
            return copy;
        }

        public bool IsEmpty => Streets.Count == 0 && Rooms.Count == 0 && Excluded.Count == 0 && StreetBoxes.Count == 0 && RoomBoxes.Count == 0
            && ExcludedBoxes.Count == 0 && !HasVolume && ShellObjects.Count == 0 && ShellPieces.Count == 0;

        public bool HasStreets => Streets.Count > 0 || StreetBoxes.Count > 0;

        // Whether an open space's region is the streets (ProbeOutdoorScope). Off: the region is everything outside the rooms, and
        // the streets still make their zones open ground, not rooms.
        public bool StreetsMakeRegion { get; set; } = true;

        public HashSet<Transform> Of(ProbeAreaKind kind) => kind == ProbeAreaKind.Street ? Streets : kind == ProbeAreaKind.Rooms ? Rooms
            : kind == ProbeAreaKind.Volume ? Volumes : Excluded;

        public List<ProbeTurnedBox> BoxesOf(ProbeAreaKind kind) => kind == ProbeAreaKind.Street ? StreetBoxes : kind == ProbeAreaKind.Rooms ? RoomBoxes
            : kind == ProbeAreaKind.Volume ? VolumeBoxes : ExcludedBoxes;

        public bool HasVolume => VolumeEnabled || VolumeBoxes.Count > 0;

        // Why nothing can be calculated in the volume, in words for the user: it is on and has no bounds. Null: no volume, or one
        // with bounds. No calculation starts with it: every place of the scene would lie outside.
        public string VolumeProblem
        {
            get
            {
                if (!HasVolume || VolumeBoxes.Count > 0)
                    return null;
                string names = VolumeNames.Count > 0 ? " " + string.Join(", ", VolumeNames.Select(name => $"\"{name}\"")) : "";
                string which = VolumeNames.Count > 1 ? $"The Volumes{names} have" : $"The Volume{names} has";
                return which + " no bounds, so the whole scene is outside: "
                    + (Volumes.Count > 0 ? "no box can be taken from the objects picked (no mesh and no box collider, or a flat one). " : "no box and no object of the scene. ")
                    + "In step 1 press Add Box, or untick the area to calculate everything.";
            }
        }

        // Whether a point is calculated: in the volume, or anywhere when the scene has none.
        public bool InVolume(Vector3 point) => !HasVolume || VolumeBoxes.Any(box => box.Contains(point));

        // The part of a region the volume takes: the region cut to the box around the volume's boxes that reach it. False when
        // none does.
        public bool Clip(ref Bounds region)
        {
            bool any = false;
            Bounds around = default;
            foreach (var box in VolumeBoxes)
            {
                if (!box.Intersects(region))
                    continue;
                if (any)
                    around.Encapsulate(box.Bounds);
                else
                    around = box.Bounds;
                any = true;
            }
            if (!any)
                return false;
            var min = Vector3.Max(region.min, around.min);
            var max = Vector3.Min(region.max, around.max);
            region.SetMinMax(min, max);
            return true;
        }

        // What of a region lies outside every box: the region less each box in turn, as boxes that do not overlap.
        public static List<Bounds> Outside(Bounds region, IReadOnlyList<Bounds> boxes)
        {
            var pieces = new List<Bounds> { region };
            foreach (var box in boxes)
            {
                var left = new List<Bounds>();
                foreach (var piece in pieces)
                    Subtract(piece, box, left);
                pieces = left;
            }
            return pieces;
        }

        // A box less another: up to six slabs around what the two share, cut off side by side.
        private static void Subtract(Bounds piece, Bounds box, List<Bounds> into)
        {
            Vector3 min = piece.min, max = piece.max;
            if (box.min.x >= max.x || box.max.x <= min.x || box.min.y >= max.y || box.max.y <= min.y || box.min.z >= max.z || box.max.z <= min.z)
            {
                into.Add(piece);
                return;
            }
            for (int axis = 0; axis < 3; axis++)
            {
                if (box.min[axis] > min[axis])
                {
                    var top = max;
                    top[axis] = box.min[axis];
                    Keep(min, top, into);
                    min[axis] = box.min[axis];
                }
                if (box.max[axis] < max[axis])
                {
                    var bottom = min;
                    bottom[axis] = box.max[axis];
                    Keep(bottom, max, into);
                    max[axis] = box.max[axis];
                }
            }
        }

        private static void Keep(Vector3 min, Vector3 max, List<Bounds> into)
        {
            var slab = new Bounds();
            slab.SetMinMax(min, max);
            into.Add(slab);
        }

        public bool InStreet(Transform transform) => Within(transform, Streets);

        public bool IsExcluded(Transform transform) => Within(transform, Excluded);

        // Whether no probe goes at a point: in an Exclude area's box, or outside the calculation's volume.
        public bool InExcludedBox(Vector3 point) => ExcludedBoxes.Any(box => box.Contains(point)) || !InVolume(point);

        // Whether a street's box takes in a collider's box: the boxes pick colliders by overlap.
        public bool InStreetBox(Bounds bounds) => StreetBoxes.Any(box => box.Intersects(bounds));

        private static bool Within(Transform transform, HashSet<Transform> set)
        {
            if (set.Count == 0)
                return false;
            for (var current = transform; current != null; current = current.parent)
            {
                if (set.Contains(current))
                    return true;
            }
            return false;
        }
    }
}
