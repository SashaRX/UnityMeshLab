// FileIdRebind.Lods.cs — the levels of the LODGroups that scenes and prefabs keep of their own, when renderers they show
// leave a model's file. A slot left naming nothing keeps its level: the object is gone at that distance, and every list of
// the model's LODs goes on offering a level the model no longer has. So another LOD of the same part stands in for the one
// that left, and a level that shows nothing more, or what the level before it shows, leaves the group with the distance it
// covered given to that level. A group whose levels or slots a file built on its prefab sets by number keeps them all: that
// file's numbers would name other levels else.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        /// <summary>Objects that leave an asset, by ID, and for a renderer among them the one shown in its place in a LODGroup.</summary>
        internal sealed class Removal
        {
            internal readonly HashSet<long> ids;
            /// <summary>By a removed renderer: the kept ones of the same part of the model, the nearest LOD first.</summary>
            internal readonly Dictionary<long, long[]> standIns = new Dictionary<long, long[]>();
            /// <summary>
            /// By a removed renderer: the kept one that stands at its path once the asset is written (a LOD deleted, a new one
            /// named as it). Its ID is that one's from then on, objects being numbered by their paths.
            /// </summary>
            internal readonly Dictionary<long, long> followedBy = new Dictionary<long, long>();

            internal Removal(IEnumerable<long> ids, IReadOnlyDictionary<long, long[]> standIns = null, IReadOnlyDictionary<long, long> followedBy = null)
            {
                this.ids = new HashSet<long>(ids ?? Array.Empty<long>());
                if (standIns != null)
                    foreach (var pair in standIns) this.standIns[pair.Key] = pair.Value;
                if (followedBy != null)
                    foreach (var pair in followedBy) this.followedBy[pair.Key] = pair.Value;
            }

            /// <summary>The same removal for the objects <paramref name="ids"/> alone.</summary>
            internal Removal Of(IEnumerable<long> ids) => new Removal(ids, standIns, followedBy);

            internal bool Same(Removal other)
                => ids.SetEquals(other.ids) && Same(followedBy, other.followedBy, (a, b) => a == b) && Same(standIns, other.standIns, (a, b) => a.SequenceEqual(b));

            static bool Same<T>(Dictionary<long, T> a, Dictionary<long, T> b, Func<T, T, bool> equal)
                => a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var value) && equal(pair.Value, value));
        }

        const string LevelsField = "  m_LODs:", LevelStart = "  - ", SlotStart = "    - renderer: {fileID: ", HeightField = "screenRelativeHeight: ",
            OverrideStart = "    - ", OverriddenLevels = "propertyPath: m_LODs.Array.", OverriddenSlot = "      " + OverriddenLevels + "data[", SlotEnd = ".renderer",
            OverriddenValue = "      objectReference: {fileID: ", OverrideTarget = "- target: {fileID: ";

        // One level of a LODGroup as its document has it: its lines [start, end), the line of its height, its renderers' lines.
        sealed class LodLevel
        {
            internal int start, end, height = -1;
            internal readonly List<(int line, long id)> slots = new List<(int line, long id)>();
            /// <summary>Whether a renderer of it left; what it shows then.</summary>
            internal bool changed;
            /// <summary>Its slots a stand-in took, and those that went.</summary>
            internal int stoodIn, left;
            internal readonly HashSet<long> shown = new HashSet<long>();

            internal bool ShowsNoMoreThan(LodLevel before)
                => shown.Count == 0 ? changed : (changed || before != null && before.changed) && before != null && shown.SetEquals(before.shown);
        }

        sealed partial class DropPass
        {
            // The stand-ins by the IDs the files built on this one know them by, and by those this file's own references do
            // (a scene gives an instance's object an ID of its own).
            readonly Dictionary<long, long[]> innerStandIns = new Dictionary<long, long[]>(), standInsHere = new Dictionary<long, long[]>();

            /// <summary>Whether a file built on this one sets levels or slots of the LODGroup of that ID by number; null where none is.</summary>
            internal Func<long, bool> setByNumber;

            readonly Dictionary<long, long> innerFollowedBy = new Dictionary<long, long>();
            // The documents of this file that stand for a renderer another takes the place of (Followed), and, by the document of
            // one that left all the same, that of the one there now.
            readonly HashSet<long> followed = new HashSet<long>();
            readonly Dictionary<long, long> placeTaken = new Dictionary<long, long>();
            // Where there is one: the LODGroups that show a renderer, by its ID.
            ILookup<long, Doc> groupsOf;

            /// <summary>What this file's own objects lost. What stays for a LODGroup here (Followed) left for a file built on this one, which goes by the same rule.</summary>
            internal Removal Inner => new Removal(gone.Concat(followed), innerStandIns, innerFollowedBy);

            /// <summary>
            /// The renderers a LODGroup of this file shows whose place another takes in the same write: they do not leave it
            /// (after <see cref="Instances"/>, before <see cref="Subtrees"/>). Not where this file names the one that takes the
            /// place too: the slot takes that one then, as the first that stands in.
            /// </summary>
            internal void Followed()
            {
                if (followedBy.Count == 0) return;
                var named = new HashSet<(long instance, long id)>(docs.Where(d => d.correspondingGuid == source).Select(d => (d.prefabInstance, d.correspondingId)));
                var stay = new HashSet<long>(docs.Where(d => d.correspondingGuid == source && followedBy.TryGetValue(d.correspondingId, out long by)
                    && !removed.Contains(by) && !named.Contains((d.prefabInstance, by))).Select(d => d.id));
                if (stay.Count == 0) return;
                foreach (var doc in docs)
                    if (doc.type == LodGroupClass) followed.UnionWith(ReadLevels(doc).SelectMany(level => level.slots).Select(slot => slot.id).Where(stay.Contains));
                    else if (doc.type == PrefabInstanceClass) followed.UnionWith(OverriddenSlots(doc, stay.Contains).Select(slot => slot.id));
                gone.ExceptWith(followed);
            }

            // The line by which one of those documents says what it stands for: true again once the asset is written.
            bool SaysWhatFollowed(int i) => followed.Count > 0 && lines.At(i).Has(0, CorrespondingField) && DocOf(i) is Doc doc && followed.Contains(doc.id);

            /// <summary>The LODGroups of this file without what left them (after <see cref="Subtrees"/>, before <see cref="Clear"/>).</summary>
            internal void Levels()
            {
                if (gone.Count == 0) return;
                FindStandIns();
                if (placeTaken.Count > 0)
                    groupsOf = docs.Where(d => !d.deleted && d.type == LodGroupClass).SelectMany(d => ReadLevels(d).SelectMany(level => level.slots).Select(slot => (slot.id, d)))
                        .ToLookup(s => s.id, s => s.d);
                foreach (var doc in docs.Where(d => !d.deleted))
                    if (doc.type == LodGroupClass) LevelsOf(doc);
                    else if (doc.type == PrefabInstanceClass) FillOverridden(doc);
            }

            // An instance's object that is named in this file has a document that says what it stands for: the stand-in of a
            // removed one is the object of the same instance that stands for the renderer kept.
            void FindStandIns()
            {
                if (standIns.Count == 0) return;
                var kept = new Dictionary<(long instance, long id), long>();
                foreach (var doc in docs.Where(d => !d.deleted && d.correspondingGuid == source))
                    // One that stays for the renderer that takes its place stands for that one.
                    kept[(doc.prefabInstance, followed.Contains(doc.id) ? followedBy[doc.correspondingId] : doc.correspondingId)] = doc.id;
                foreach (var doc in docs.Where(d => d.correspondingGuid == source))
                {
                    if (!standIns.TryGetValue(doc.correspondingId, out var lods)) continue;
                    var here = lods.Where(id => kept.ContainsKey((doc.prefabInstance, id))).Select(id => kept[(doc.prefabInstance, id)]).ToArray();
                    if (here.Length > 0) standInsHere[doc.id] = here;
                    if (followedBy.TryGetValue(doc.correspondingId, out long by) && kept.TryGetValue((doc.prefabInstance, by), out long takes)) placeTaken[doc.id] = takes;
                }
            }

            void LevelsOf(Doc doc)
            {
                var levels = ReadLevels(doc);
                if (!levels.Any(level => level.slots.Any(slot => gone.Contains(slot.id)))) return;
                // A stand-in is one the group shows: what it was set not to show does not come in, but for one put in the place
                // of a renderer it did show, unless that is another group's (the next of three props, renumbered into its name).
                var named = levels.SelectMany(level => level.slots).Select(slot => slot.id).ToList();
                var shown = new HashSet<long>(named.Where(id => !gone.Contains(id)));
                shown.UnionWith(named.Where(placeTaken.ContainsKey).Select(id => placeTaken[id]).Where(id => groupsOf[id].All(d => d == doc)));
                bool numbered = setByNumber != null && setByNumber(doc.id);
                foreach (var level in levels) FillSlots(level, shown, numbered);
                if (numbered)
                {
                    count.stoodIn += levels.Sum(level => level.stoodIn);
                    return;
                }
                LodLevel before = null;
                foreach (var level in levels)
                {
                    // The last one left is kept with nothing in it: the group is the user's, and none has no level.
                    if (!level.ShowsNoMoreThan(before) || (before == null && level == levels[levels.Count - 1]))
                    {
                        before = level;
                        count.stoodIn += level.stoodIn;
                        count.cleared += level.left;
                        continue;
                    }
                    for (int i = level.start; i < level.end; i++) cut[i] = true;
                    if (before != null) TakeHeight(before, level);
                    count.levels++;
                }
            }

            // Each slot of a renderer that left takes the nearest one of its part the group shows, unless the level shows that
            // one; else it goes, or stays with nothing in it (Clear) where the slots after it are set by number.
            void FillSlots(LodLevel level, HashSet<long> shown, bool numbered)
            {
                level.shown.UnionWith(level.slots.Select(slot => slot.id).Where(id => id != 0 && !gone.Contains(id)));
                foreach (var (line, id) in level.slots.Where(slot => gone.Contains(slot.id)))
                {
                    level.changed = true;
                    long by = standInsHere.TryGetValue(id, out var lods) ? lods.FirstOrDefault(shown.Contains) : 0;
                    if (by != 0 && level.shown.Add(by))
                    {
                        Refer(line, id, by);
                        level.stoodIn++;
                    }
                    else if (!numbered)
                    {
                        CutItem(line, level.end);
                        level.left++;
                    }
                }
            }

            void Refer(int line, long id, long by) => lines[line] = lines[line].Replace($"{{fileID: {id}}}", $"{{fileID: {by}}}");

            // The levels an instance sets otherwise than its asset's LODGroup has them: the stand-in takes the slot here too, one
            // that another slot is set to before the rest (what the asset's own slots show is not said here). One this file does
            // not name leaves no slot set to nothing over the asset's: the entry goes, and the asset's own slot, filled in its
            // own file, shows again.
            void FillOverridden(Doc doc)
            {
                var left = OverriddenSlots(doc, gone.Contains).ToList();
                if (left.Count == 0) return;
                var shown = new HashSet<long>(OverriddenSlots(doc, id => id != 0 && !gone.Contains(id)).Select(slot => slot.id));
                foreach (var (i, entry, id) in left)
                    if (standInsHere.TryGetValue(id, out var lods))
                    {
                        Refer(i, id, lods.OrderBy(by => !shown.Contains(by)).First());
                        count.stoodIn++;
                    }
                    else
                    {
                        CutItem(entry, doc.end);
                        count.overrides++;
                    }
            }

            // The slots of a LODGroup's levels the instance sets to one of those: the value's line, its entry's first, and which.
            IEnumerable<(int line, int entry, long id)> OverriddenSlots(Doc doc, Func<long, bool> of)
            {
                for (int i = doc.start + 1; i < doc.end; i++)
                {
                    if (cut[i] || inString[i] || !lines.HoldsBrace(i)) continue;
                    var line = lines.At(i);
                    if (!line.Has(0, OverriddenValue) || !line.Number(OverriddenValue.Length, out long id, out int end) || !line.Has(end, "}")
                        || !of(id)) continue;
                    int entry = SlotEntry(i, doc.start);
                    if (entry >= 0) yield return (i, entry, id);
                }
            }

            // The first line of the override whose value stands at line i, when it is of a slot of a LODGroup's level; else -1.
            int SlotEntry(int i, int from)
            {
                bool slot = false;
                for (int k = i - 1; k > from; k--)
                {
                    var line = lines.Trimmed(k);
                    slot |= line.Has(0, OverriddenSlot) && line.Has(line.Length - SlotEnd.Length, SlotEnd);
                    if (line.Has(0, OverrideStart)) return slot ? k : -1;
                }
                return -1;
            }

            // The distance a level that left covered goes to the one before it: the object would not be drawn there else.
            void TakeHeight(LodLevel level, LodLevel left)
            {
                if (level.height < 0 || left.height < 0) return;
                string own = lines[level.height], other = lines[left.height];
                lines[level.height] = own.Substring(0, own.IndexOf(HeightField, StringComparison.Ordinal)) + other.Substring(other.IndexOf(HeightField, StringComparison.Ordinal));
            }

            List<LodLevel> ReadLevels(Doc doc)
            {
                var levels = new List<LodLevel>();
                int i = doc.start + 1;
                while (i < doc.end && (inString[i] || !(lines.Trimmed(i).Length == LevelsField.Length && lines.At(i).Has(0, LevelsField)))) i++;
                LodLevel level = null;
                for (i++; i < doc.end; i++)
                {
                    var line = lines.Trimmed(i);
                    bool starts = line.Has(0, LevelStart);
                    if (!starts && line.Indent <= 2) break;
                    if (starts)
                    {
                        level = new LodLevel { start = i };
                        levels.Add(level);
                    }
                    if (level != null) ReadLevelLine(level, line, i);
                }
                return levels;
            }

            static void ReadLevelLine(LodLevel level, Line line, int i)
            {
                level.end = i + 1;
                // Four in: a level's own field, also the first, which its dash stands before.
                if (line.Has(4, HeightField)) level.height = i;
                else if (line.Has(0, SlotStart) && line.Number(SlotStart.Length, out long id, out _)) level.slots.Add((i, id));
            }
        }

        /// <summary>
        /// The LODGroups whose levels or slots a scene or a prefab built on theirs sets by their number (a distance dragged on
        /// an instance): read from the files' texts when first asked, by the GUID of the group's file and its ID there.
        /// </summary>
        internal sealed class LevelsSetByNumber
        {
            readonly Func<IEnumerable<string>> texts;
            readonly Func<string, string> prefabText;
            HashSet<(string guid, long id)> groups;

            /// <param name="texts">The texts of the files that may set some.</param>
            /// <param name="prefabText">The text of the prefab of a GUID; null for an asset that is none, or is binary.</param>
            internal LevelsSetByNumber(Func<IEnumerable<string>> texts, Func<string, string> prefabText)
            {
                this.texts = texts;
                this.prefabText = prefabText;
            }

            internal bool Contains(string guid, long id)
            {
                groups ??= Read();
                return groups.Contains((guid, id & InstanceMask));
            }

            HashSet<(string guid, long id)> Read()
            {
                var found = new HashSet<(string guid, long id)>();
                var pending = new Queue<(string guid, long id)>();
                void Add(string guid, long id)
                {
                    if (found.Add((guid, id & InstanceMask))) pending.Enqueue((guid, id & InstanceMask));
                }
                foreach (string text in texts()) ReadTargets(text, Add);
                // An override names the group by the ID it has in the prefab placed: the prefab nested there has it by another,
                // which of its instances' objects it is not being said. An ID no group has is asked about by nobody.
                var nested = new Dictionary<string, List<(long instance, string source)>>(StringComparer.Ordinal);
                while (pending.Count > 0)
                {
                    var (guid, id) = pending.Dequeue();
                    if (!nested.TryGetValue(guid, out var instances)) nested[guid] = instances = Instances(prefabText(guid));
                    foreach (var (instance, source) in instances) Add(source, instance ^ id);
                }
                return found;
            }

            static void ReadTargets(string text, Action<string, long> add)
            {
                for (int at = text.IndexOf(OverriddenLevels, StringComparison.Ordinal); at >= 0;
                    at = text.IndexOf(OverriddenLevels, at + OverriddenLevels.Length, StringComparison.Ordinal))
                {
                    // The entry's first line, the one before or (a long line wrapped) two before.
                    int target = text.LastIndexOf(OverrideTarget, at, StringComparison.Ordinal);
                    if (target < 0) continue;
                    var line = new Line(text, target, at - target);
                    if (line.Number(OverrideTarget.Length, out long id, out int end) && line.Has(end, GuidStart) && end + GuidStart.Length + 32 <= line.Length)
                        add(text.Substring(target + end + GuidStart.Length, 32), id);
                }
            }

            static List<(long instance, string source)> Instances(string text)
                => text == null ? new List<(long instance, string source)>() : InstancesIn(new TextLines(text)).ToList();
        }
    }
}
