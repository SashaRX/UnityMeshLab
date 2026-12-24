// FileIdRebind.Passes.cs — the passes of one change over the text of the files that use the model: a file is split into
// its lines once, however many passes go over it (a level of a hundred thousand objects goes through one for the model
// and one for each prefab built on it), and the passes can be made ahead on a worker, the write taking those of every
// file that still stands as it was read for them.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        // A file's text as its lines, kept between the passes over it.
        sealed class TextLines
        {
            internal YamlLines lines;
            // Lines that carry on a string from above: text, never a reference or a header. A pass changes IDs or takes
            // whole entries out, so what is a string stays one.
            internal readonly bool[] inString;

            internal TextLines(string text)
            {
                lines = new YamlLines(text);
                inString = StringLines(lines);
            }

            /// <summary>Takes the lines marked in <paramref name="cut"/> out; whether there were any.</summary>
            internal bool Remove(bool[] cut)
            {
                if (Array.IndexOf(cut, true) < 0) return false;
                int kept = 0;
                for (int i = 0; i < lines.Count; i++)
                    if (!cut[i]) inString[kept++] = inString[i];
                lines = new YamlLines(lines.Text(cut));
                return true;
            }

            internal string Text => lines.Text();
        }

        // One pass over a file: what it is asked, then what it answered. A drop or a rebind of one asset's objects.
        sealed class Pass
        {
            internal string source;
            // A drop: the objects of the source that left it. Null for a rebind.
            internal Removal dropped;
            // A rebind: the objects of the source that moved, old ID to new. Null for a drop.
            internal IReadOnlyDictionary<long, long> moved;

            internal bool changed;
            // What a drop took out of the file, the file's own objects that left with it, the objects it was told that the
            // assets nested in the file hold, by the asset, and which of the LODGroups it asked about have levels set by number.
            internal Dropped lost;
            internal Removal gone;
            internal Dictionary<string, HashSet<long>> told;
            internal Dictionary<long, bool> numbered;
            // What a rebind moved inside the file, old ID to new.
            internal Dictionary<long, long> inner;

            internal void Over(TextLines lines, Func<string, HashSet<long>> objectsOf, Func<long, bool> setByNumber)
            {
                if (dropped == null)
                {
                    inner = Rebind(lines, source, moved, out changed);
                    return;
                }
                lost = new Dropped();
                var asked = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
                var groups = new Dictionary<long, bool>();
                changed = Drop(lines, source, dropped, lost, g => asked[g] = objectsOf(g), id => groups[id] = setByNumber(id), out gone);
                told = asked;
                numbered = groups;
            }

            /// <summary>Whether this pass, made ahead, answers <paramref name="wanted"/>: the same change of the same asset's
            /// objects, the assets and the LODGroups it was told about being now as they were then.</summary>
            internal bool Answers(Pass wanted, Func<string, HashSet<long>> objectsOf, Func<long, bool> setByNumber)
            {
                if (source != wanted.source || (dropped == null) != (wanted.dropped == null)) return false;
                if (dropped != null)
                    return dropped.Same(wanted.dropped) && told.All(asset => asset.Value.SetEquals(objectsOf(asset.Key)))
                        && numbered.All(group => group.Value == setByNumber(group.Key));
                return ReferenceEquals(moved, wanted.moved)
                    || (moved.Count == wanted.moved.Count && moved.All(pair => wanted.moved.TryGetValue(pair.Key, out long now) && now == pair.Value));
            }
        }

        // One file's text under the passes of a change, in the order they are asked for. A pass made ahead over the same
        // text is taken as it was answered; from the first one that differs on, the passes are made here.
        sealed class FilePasses
        {
            internal readonly string text;
            readonly FilePasses ahead;
            readonly List<Pass> made = new List<Pass>();
            // The text as the passes so far leave it; null while they are the ones made ahead.
            TextLines lines;
            string result;

            internal FilePasses(string text, FilePasses ahead)
            {
                this.text = text;
                this.ahead = ahead != null && ahead.text == text ? ahead : null;
            }

            internal bool Changed => made.Any(p => p.changed);
            // The passes made here, not taken from the ones ahead.
            internal int Worked { get; private set; }

            internal Pass Make(Pass pass, Func<string, HashSet<long>> objectsOf, Func<long, bool> setByNumber)
            {
                int at = made.Count;
                if (lines == null && ahead != null && at < ahead.made.Count && ahead.made[at].Answers(pass, objectsOf, setByNumber)) pass = ahead.made[at];
                else
                {
                    pass.Over(Lines(), objectsOf, setByNumber);
                    Worked++;
                }
                made.Add(pass);
                result = null;
                return pass;
            }

            TextLines Lines()
            {
                if (lines != null) return lines;
                lines = new TextLines(text);
                foreach (var pass in made)
                {
                    var (told, numbered) = (pass.told, pass.numbered);
                    pass.Over(lines, g => told[g], id => numbered[id]);
                }
                return lines;
            }

            /// <summary>The text after every pass.</summary>
            internal string Result()
            {
                if (!Changed) return text;
                return result ??= lines == null && ahead != null && ahead.made.Count == made.Count ? ahead.Result() : Lines().Text;
            }

            // The passes are over: only what the write needs of them is kept.
            internal void Finish()
            {
                Result();
                lines = null;
            }
        }

        /// <summary>
        /// The passes of <see cref="Apply(string, IReadOnlyDictionary{long, long}, List{string}, Removal, List{string})"/>
        /// made ahead over <paramref name="files"/>, brought up to date first, in the steps of the caller's job: on a worker,
        /// the frames given back to the editor meanwhile. The write then takes those of every file that still stands as it was
        /// read here and goes over the others itself, so a change of a file in between is never lost, only worked out again.
        /// What a drop asks of an asset nested in the files is Unity's to answer: an asset a step, on the main thread.
        /// </summary>
        internal static IEnumerator<float> ApplyAhead(ProjectFiles files, string guid, IReadOnlyDictionary<long, long> moved,
            Removal dropped, float progress)
        {
            files.ahead = null;
            bool dropping = dropped != null && dropped.ids.Count > 0;
            if (string.IsNullOrEmpty(guid) || !(dropping || (moved != null && moved.Count > 0))) yield break;
            var known = dropping ? KnownBefore(guid, dropped.ids, moved) : new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
            if (dropping) yield return progress;
            bool looked = false;

            // The passes with what is known of the nested assets, those it is not known of noted: taken as empty, their passes
            // are made again once it is. Null when they cannot be made: the write then makes them itself and says what failed.
            Passes Make(Passes before, HashSet<string> unknown, CancellationToken token)
            {
                HashSet<long> ObjectsOf(string asset)
                {
                    if (known.TryGetValue(asset, out var ids)) return ids;
                    unknown.Add(asset);
                    return new HashSet<long>();
                }
                try
                {
                    if (!looked) files.Refresh(token);
                    looked = true;
                    var passes = new Passes(files, ObjectsOf, before, token);
                    passes.Make(guid, dropped, moved);
                    return passes;
                }
                catch (Exception ex) when (!(ex is OperationCanceledException || ex is OutOfMemoryException))
                {
                    UvtLog.Verbose("[FBX Rename] The files that use the model could not be gone over ahead of the write: " + ex.Message);
                    return null;
                }
            }

            Passes made = null;
            while (true)
            {
                var before = made;
                var unknown = new HashSet<string>(StringComparer.Ordinal);
                using (var work = UiJob.Wait("Going over the files that use the model", token => Make(before, unknown, token), passes => made = passes, progress))
                    while (work.MoveNext()) yield return work.Current;
                if (made == null) yield break;
                if (unknown.Count == 0) break;
                foreach (string asset in unknown)
                {
                    ObjectIdsOf(asset, known);
                    yield return progress;
                }
            }
            files.ahead = made;
        }

        /// <summary>The files a change of an asset goes over, each with its passes, and what the drop took out of each.</summary>
        internal sealed class Passes
        {
            readonly ProjectFiles read;
            readonly Func<string, HashSet<long>> objectsOf;
            readonly CancellationToken token;
            // The LODGroups whose levels a file sets by number, as the files stood before the change: every file that sets
            // some of a prefab with the asset in it is one of the asset's users itself.
            readonly LevelsSetByNumber setByNumber;
            readonly SortedDictionary<string, FilePasses> files = new SortedDictionary<string, FilePasses>(StringComparer.Ordinal);
            // Every pass over the prefabs so far, in order: the other files take them after.
            readonly List<Pass> asked = new List<Pass>();
            internal readonly Dictionary<string, Dropped> lost = new Dictionary<string, Dropped>(StringComparer.OrdinalIgnoreCase);

            /// <summary><paramref name="objectsOf"/> answers, by an asset's GUID, the IDs of every object it holds;
            /// <paramref name="ahead"/>: the passes of the same change made before, or null.</summary>
            internal Passes(ProjectFiles read, Func<string, HashSet<long>> objectsOf, Passes ahead, CancellationToken token)
            {
                this.read = read;
                this.objectsOf = objectsOf;
                this.token = token;
                foreach (string file in read.Users)
                {
                    FilePasses before = null;
                    ahead?.files.TryGetValue(file, out before);
                    files[file] = new FilePasses(read.Text(file), before);
                }
                setByNumber = new LevelsSetByNumber(() => files.Values.Select(f => f.text), PrefabText);
            }

            // The prefab of that GUID as it stood before the change; null for another asset, or one saved as binary.
            string PrefabText(string guid)
            {
                prefabs ??= files.Keys.Where(IsPrefab).Where(f => !string.IsNullOrEmpty(read.GuidOf(f)) && IsText(files[f].text))
                    .GroupBy(f => read.GuidOf(f), StringComparer.Ordinal).ToDictionary(g => g.Key, g => files[g.First()].text, StringComparer.Ordinal);
                return prefabs.TryGetValue(guid, out string text) ? text : null;
            }

            Dictionary<string, string> prefabs;

            /// <summary>Each file the change alters, with its text after it.</summary>
            internal IEnumerable<(string file, string text)> Changed
                => files.Where(f => f.Value.Changed).Select(f => (f.Key, f.Value.Result()));

            /// <summary>How many passes over a file were made here, not taken from the ones made ahead.</summary>
            internal int Worked => files.Values.Sum(f => f.Worked);

            /// <summary>
            /// Every pass of the change of the asset <paramref name="guid"/>: what the files set on its objects
            /// <paramref name="dropped"/> taken out of them, then the references to those of <paramref name="moved"/> following.
            /// </summary>
            internal void Make(string guid, Removal dropped, IReadOnlyDictionary<long, long> moved)
            {
                if (dropped != null && dropped.ids.Count > 0) DropThrough(guid, dropped);
                if (moved != null && moved.Count > 0) RebindThrough(guid, moved);
                foreach (var file in files)
                {
                    // Nothing is built on a scene or another asset: its passes in a row, so that the lines of one large
                    // scene at a time are held.
                    if (!IsPrefab(file.Key))
                        foreach (var pass in asked) Over(file.Key, file.Value, pass);
                    file.Value.Finish();
                }
            }

            // Drop through the prefabs, then through those built on a prefab that lost objects, one nesting level a step.
            void DropThrough(string guid, Removal dropped)
            {
                var pending = new Queue<(string guid, Removal removal)>();
                pending.Enqueue((guid, dropped));
                var visited = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
                while (pending.Count > 0)
                {
                    var (source, removal) = pending.Dequeue();
                    if (!visited.TryGetValue(source, out var seen)) visited[source] = seen = new HashSet<long>();
                    var fresh = removal.Of(removal.ids.Where(id => !seen.Contains(id)));
                    if (fresh.ids.Count == 0) continue;
                    seen.UnionWith(fresh.ids);
                    foreach (var (prefab, pass) in OverPrefabs(new Pass { source = source, dropped = fresh }))
                        if (pass.gone.ids.Count > 0) pending.Enqueue((prefab, pass.gone));
                }
            }

            void RebindThrough(string guid, IReadOnlyDictionary<long, long> moved)
            {
                var pending = new Queue<(string guid, IReadOnlyDictionary<long, long> moved)>();
                pending.Enqueue((guid, moved));
                // A prefab never holds itself, so each step goes one level up the nesting and the queue ends.
                while (pending.Count > 0)
                {
                    var (source, map) = pending.Dequeue();
                    foreach (var (prefab, pass) in OverPrefabs(new Pass { source = source, moved = map }))
                        if (pass.inner.Count > 0) pending.Enqueue((prefab, pass.inner));
                }
            }

            // The pass over each prefab that names its source, in path order: the GUID the files built on the prefab name it
            // by, and what the pass answered.
            IEnumerable<(string guid, Pass pass)> OverPrefabs(Pass wanted)
            {
                asked.Add(wanted);
                foreach (var file in files)
                {
                    if (!IsPrefab(file.Key)) continue;
                    var pass = Over(file.Key, file.Value, wanted);
                    string guid = read.GuidOf(file.Key);
                    if (pass != null && !string.IsNullOrEmpty(guid)) yield return (guid, pass);
                }
            }

            // The pass over one file; null when it does not name the source.
            Pass Over(string file, FilePasses text, Pass wanted)
            {
                token.ThrowIfCancellationRequested();
                if (!read.Names(file, wanted.source)) return null;
                // Only a prefab has files built on it, which may set its LODGroups' levels by number.
                string guid = IsPrefab(file) ? read.GuidOf(file) : null;
                var pass = text.Make(new Pass { source = wanted.source, dropped = wanted.dropped, moved = wanted.moved }, objectsOf,
                    id => !string.IsNullOrEmpty(guid) && setByNumber.Contains(guid, id));
                if (pass.lost == null) return pass;
                if (!lost.TryGetValue(file, out var count)) lost[file] = count = new Dropped();
                count.Add(pass.lost);
                return pass;
            }

            static bool IsPrefab(string file) => file.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
        }
    }
}
