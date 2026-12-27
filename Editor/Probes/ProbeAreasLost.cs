// ProbeAreasLost.cs — a scene's areas that went missing from the project. Their file is committed by hand: one that was not
// yet goes with "discard all changes" in version control, or is not there on another branch. This computer keeps a copy of the
// file under Library/ (LocalFolder), which follows every read and write of it. When the project has no file for the scene any
// more, or a damaged one, the copy is what was lost: the set offers it (Lost), and the user takes it back or leaves it.
//
// Beside the scene's other local files: .copy, the project's file as it was last known; .lost, areas offered back and not
// answered for yet; .answered, those the user did not want, so that the same ones are not offered twice.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class ProbeAreaSet
    {
        internal const string CopyEnding = ".copy", LostEnding = ".lost", AnsweredEnding = ".answered";

        // The areas of this scene the project lost and this computer still has; null: none, or answered.
        public ProbeAreaSet Lost { get; private set; }

        // When a set read from this computer's copy was last known to be the project's.
        public DateTime KeptAt { get; private set; }

        // What taking the lost areas back would bring: those this set does not have as they are. Empty when all it would bring is
        // the area a calculation adds by itself.
        public List<ProbeArea> LostNow()
        {
            var gone = Lost == null ? new List<ProbeArea>() : Lost.areas.Where(area => !Has(area)).ToList();
            return gone.Any(area => !area.IsAsCalculationAdds) ? gone : new List<ProbeArea>();
        }

        // The lost areas join the set, which keeps its own: a scene lost its areas and got new ones since. Not kept is an area a
        // calculation added since by itself, where the lost set had decided on the rooms of the hierarchy already.
        public void TakeLost()
        {
            if (Lost != null)
                Take(Lost);
        }

        // Taken back and saved: nothing is lost any more.
        public void LostTaken() => LostTaken(LocalFolder);

        internal void LostTaken(string localFolder) => Settle(own => File.Delete(own + LostEnding), localFolder);

        // Not wanted: kept for a look, and not offered again.
        public void LeaveLost() => LeaveLost(LocalFolder);

        internal void LeaveLost(string localFolder) => Settle(own =>
        {
            ProbeJsonFile.Write(own + AnsweredEnding, JsonUtility.ToJson(Lost, true));
            File.Delete(own + LostEnding);
        }, localFolder);

        // The answer stands for this session where it cannot be written; the next one asks again.
        private void Settle(Action<string> settle, string localFolder)
        {
            if (Lost == null)
                return;
            Try(() => settle(ProbeDraft.PathFor(localFolder, scenePath)), "what was answered about the lost areas could not be kept");
            Lost = null;
        }

        private bool Has(ProbeArea area)
        {
            string text = JsonUtility.ToJson(area);
            return areas.Any(mine => JsonUtility.ToJson(mine) == text);
        }

        private void Take(ProbeAreaSet from)
        {
            if (from.structureByDefault || from.areas.Any(area => area.structure))
                areas.RemoveAll(area => area.IsAsCalculationAdds);
            areas.AddRange(from.areas.Where(area => !Has(area)).ToList());
            structureByDefault |= from.structureByDefault;
        }

        // The project's file as it is now, for the day it is gone. A second chance only: what goes wrong with it never stands in
        // the way of the areas themselves, and a file held by another program is not waited for. True when the copy was another:
        // the project's file was changed outside this computer's window.
        private bool KeepCopy(string localFolder, string text)
        {
            string copy = ProbeDraft.PathFor(localFolder, scenePath) + CopyEnding;
            bool another = false;
            Try(() =>
            {
                if (TextAt(copy) == text)
                    return;
                ProbeJsonFile.Write(copy, text, overwrite: true, giveUp: () => true);
                another = true;
            }, "this computer's copy of the areas could not be kept");
            return another;
        }

        // What the project lost of this scene's areas. gone: its file is not there, or was damaged, and nothing took its place;
        // fromOutside: its file is one this window did not write.
        private void FindLost(string localFolder, bool gone, bool fromOutside)
        {
            Try(() =>
            {
                string own = ProbeDraft.PathFor(localFolder, scenePath);
                if (gone)
                    OfferCopy(own);
                Lost = Kept(own + LostEnding);
            }, "this computer's copy of the areas could not be read");
            // Back in the project by another way (the branch with them, a file put back): the offer is over.
            if (LostNow().Count == 0)
                LostTaken(localFolder);
            // Back as someone changed them meanwhile (a pull, a stash put back): those are the scene's areas.
            else if (fromOutside && Lost.areas.All(area => areas.Any(mine => mine.name == area.name && mine.kind == area.kind)))
                LeaveLost(localFolder);
        }

        private void OfferCopy(string own)
        {
            string copy = own + CopyEnding;
            // Areas lost by a version that kept no copy: as they were when they moved from Library/ into the project.
            if (new[] { CopyEnding, LostEnding, AnsweredEnding }.All(ending => !File.Exists(own + ending)))
                copy = own + MovedEnding;
            var gone = Kept(copy);
            if (gone == null || gone.areas.All(area => area.IsAsCalculationAdds))
                return;
            var answered = Kept(own + AnsweredEnding);
            if (answered != null && gone.areas.All(answered.Has))
                return;
            Offer(own, gone);
            File.Delete(copy);
            UvtLog.Warn($"Light probes: {gone.areas.Count} area(s) of {scenePath} are no longer in {ProjectFolder}. This computer still has them: "
                + "the Light Probes tab offers them back.");
        }

        // Areas join those offered already: lost twice with no answer between.
        private static void Offer(string own, ProbeAreaSet gone)
        {
            string path = own + LostEnding;
            var lost = gone.Kept(path) ?? new ProbeAreaSet { scenePath = gone.scenePath };
            lost.Take(gone);
            ProbeJsonFile.Write(path, JsonUtility.ToJson(lost, true));
            File.SetLastWriteTimeUtc(path, gone.KeptAt);
        }

        // The scene goes by another path now: the offer goes with it.
        private void LostFollow(string localFolder)
        {
            if (Lost != null)
                Try(() => Offer(ProbeDraft.PathFor(localFolder, scenePath), Lost), "the lost areas could not be kept for the scene's new path");
        }

        // A set this computer kept for the scene; null: none, or none that can be read. Throws while the file cannot be opened:
        // nothing is written over it then.
        private ProbeAreaSet Kept(string path)
        {
            var kept = new ProbeAreaSet();
            var read = kept.ReadAreas(path, _ => { });
            if (read == ProbeJsonRead.Unreadable)
                throw new IOException(path + " cannot be opened.");
            if (read != ProbeJsonRead.Read)
                return null;
            kept.Complete(scenePath);
            kept.KeptAt = File.GetLastWriteTimeUtc(path);
            return kept;
        }

        private void Try(Action work, string failed)
        {
            try { work(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                UvtLog.Warn($"Light probes, {scenePath}: {failed}: {error.Message}");
            }
        }
    }
}
