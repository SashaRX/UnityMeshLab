// ProbeAreasLost.cs — a scene's areas that went missing from the project. Their file is committed by hand: one that was not
// yet goes with "discard all changes" in version control, or is not there on another branch. This computer keeps a copy of the
// file under Library/ (LocalFolder), which follows every read and write of it. When the project has no file for the scene any
// more, or a damaged one, the copy is what was lost: the set offers it (Lost), and the user takes it back or leaves it.
//
// Beside the scene's other local files: .copy, the project's file as it was last known; .lost, areas offered back and not
// answered for yet; .answered, those the user did not want, so that the same ones are not offered twice; .replaced.<number>,
// what the copy held when the project's file came back as another one.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed partial class ProbeAreaSet
    {
        internal const string CopyEnding = ".copy", LostEnding = ".lost", AnsweredEnding = ".answered", ReplacedEnding = ".replaced";

        // The areas of this scene the project lost and this computer still has; null: none, or answered.
        public ProbeAreaSet Lost
        {
            get => _left ? null : _lost;
            private set => (_lost, _left) = (value, false);
        }

        [NonSerialized] private ProbeAreaSet _lost;
        [NonSerialized] private bool _left, _taken;

        // The lost areas were put back (TakeLost). With the areas in the Undo steps: an Undo of that has them offered again. The
        // last word counts: put back by a Redo after they were left, they are left no more.
        public bool LostIsTaken
        {
            get => _taken;
            set
            {
                _taken = value;
                if (value)
                    _left = false;
            }
        }

        // The areas were gone from the project when this set was read; else they went earlier, or nothing is lost.
        public bool LossFound { get; private set; }

        // The project's file was another than this computer knew when this set was read, and lacked areas: those are in a file aside.
        public bool ReplacedKept { get; private set; }

        // When a set read from this computer's copy was last known to be the project's.
        public DateTime KeptAt { get; private set; }

        // The loss could not be looked at when the set was read (a file held by another program): the copy is not written over.
        [NonSerialized] private bool _lossUnread;

        // A copy held by another program is tried again a few times, for about 0.15 s in all.
        private const int CopyAsked = 6;

        // The set as it was read while the copy could not be compared with it (PutAsideReplaced): the copy is written over only
        // after that.
        [NonSerialized] private ProbeAreaSet _uncompared;

        // The copy could not follow the project's file (held by another program): the files of the offer and of the answer stay
        // until it does, since the areas put back stand in no other file of this computer.
        [NonSerialized] private bool _copyBehind;

        // What taking the lost areas back would bring. Empty when that is only the area a calculation adds by itself.
        public List<ProbeArea> LostNow()
        {
            var gone = Lost == null || LostIsTaken ? new List<ProbeArea>() : MissingOf(Lost);
            return gone.Any(area => !area.IsAsCalculationAdds) ? gone : new List<ProbeArea>();
        }

        // The lost areas join the set, which keeps its own: a scene lost its areas and got new ones since. Save it after.
        public void TakeLost()
        {
            if (Lost == null || LostIsTaken)
                return;
            Take(Lost);
            LostIsTaken = true;
        }

        // Not wanted: kept for a look, and not offered again. The answer stands for this session where it cannot be written.
        public void LeaveLost() => LeaveLost(LocalFolder);

        internal void LeaveLost(string localFolder)
        {
            if (Lost == null || LostIsTaken)
                return;
            Try(() =>
            {
                string own = ProbeDraft.PathFor(localFolder, scenePath);
                var answered = Kept(own + AnsweredEnding) ?? new ProbeAreaSet { scenePath = scenePath };
                answered.areas.AddRange(Lost.areas.Where(area => !answered.Has(area)).ToList());
                ProbeJsonFile.Write(own + AnsweredEnding, JsonUtility.ToJson(answered, true));
                File.Delete(own + LostEnding);
            }, "the answer about the lost areas could not be kept");
            _left = true;
        }

        // Areas the user took back after all, or that an Undo has offered again, are no longer among those left: lost once more,
        // they are offered once more.
        private void ForgetAnswer(string own, ProbeAreaSet back)
        {
            string path = own + AnsweredEnding;
            if (!File.Exists(path) || !(Kept(path) is ProbeAreaSet answered) || answered.areas.RemoveAll(back.Has) == 0)
                return;
            if (answered.areas.Count > 0)
                ProbeJsonFile.Write(path, JsonUtility.ToJson(answered, true));
            else
                File.Delete(path);
        }

        private bool Has(ProbeArea area)
        {
            string text = JsonUtility.ToJson(area);
            return areas.Any(mine => JsonUtility.ToJson(mine) == text);
        }

        // Whether the rooms of the hierarchy were decided on by hand: the area a calculation adds for them deleted or changed, or
        // one of the user's own.
        private bool DecidedOnRooms => !areas.Any(area => area.IsAsCalculationAdds)
            && (structureByDefault || areas.Any(area => area.kind == ProbeAreaKind.Rooms && area.structure));

        // The areas of another set this one lacks. The one a calculation adds by itself only where this set says nothing of it.
        private List<ProbeArea> MissingOf(ProbeAreaSet from)
        {
            bool hasRooms = DecidedOnRooms || areas.Any(area => area.IsAsCalculationAdds);
            // Asked once a frame while an offer stands: each area is put into words once.
            var mine = new HashSet<string>(areas.Select(area => JsonUtility.ToJson(area)));
            return from.areas.Where(area => !(hasRooms && area.IsAsCalculationAdds) && !mine.Contains(JsonUtility.ToJson(area))).ToList();
        }

        private void Take(ProbeAreaSet from)
        {
            var missing = MissingOf(from);
            // What a calculation added by itself since gives way to what the user had decided.
            if (from.DecidedOnRooms)
                areas.RemoveAll(area => area.IsAsCalculationAdds);
            // Copies: an edit of the area here is none of the set it is from.
            areas.AddRange(missing.Select(area => JsonUtility.FromJson<ProbeArea>(JsonUtility.ToJson(area))));
            structureByDefault |= from.structureByDefault;
        }

        // With the project's file read or written, this computer's own of it: the copy, for the day the file is gone, and the
        // offer as the set has it now. A second chance only: what goes wrong here never stands in the way of the areas themselves.
        // text: the project's file; null: it has none.
        private void KeepOwn(string localFolder, string text)
        {
            if (_lossUnread)
                FindLost(localFolder, gone: true, fromOutside: false);
            if (_lossUnread)
                return;
            string own = ProbeDraft.PathFor(localFolder, scenePath);
            _copyBehind = true;
            Try(() =>
            {
                if (_uncompared != null)
                {
                    _uncompared.PutAsideReplaced(localFolder);
                    ReplacedKept |= _uncompared.ReplacedKept;
                    _uncompared = null;
                }
                int asked = 0;
                if (text != null && TextAt(own + CopyEnding) != text)
                    ProbeJsonFile.Write(own + CopyEnding, text, overwrite: true, giveUp: () => ++asked > CopyAsked);
                _copyBehind = false;
            }, "this computer's copy of the areas could not be kept");
            // Of its own: a copy that is held keeps no offer from its file.
            Try(() => KeepOffer(own), "the offer of the lost areas could not be kept");
        }

        private void KeepOffer(string own)
        {
            if (LostIsTaken)
            {
                if (_copyBehind)
                    return;
                ForgetAnswer(own, this);
                File.Delete(own + LostEnding);
            }
            else if (Lost != null)
            {
                if (!File.Exists(own + LostEnding))
                    Lost.WriteLost(own);
                ForgetAnswer(own, Lost);
            }
        }

        // The project's file as just read is not the one this computer knew: changed outside its window.
        private bool ReplacesCopy(string localFolder)
        {
            bool compared = false, another = false;
            Try(() =>
            {
                another = PutAsideReplaced(localFolder);
                compared = true;
            }, "this computer's copy of the areas could not be read");
            if (!compared)
            {
                _uncompared = JsonUtility.FromJson<ProbeAreaSet>(JsonUtility.ToJson(this));
                _uncompared._onDisk = _onDisk;
            }
            return another;
        }

        // What only the file this computer knew held is put aside before the copy follows the project's: changes discarded and a
        // file pulled in one go leave no moment with none. True: the project's file is another one.
        private bool PutAsideReplaced(string localFolder)
        {
            string copy = ProbeDraft.PathFor(localFolder, scenePath) + CopyEnding, text = TextAt(copy);
            if (text != null && text != _onDisk && Kept(copy) is ProbeAreaSet known && known.areas.Any(area => !area.IsAsCalculationAdds && !Has(area)))
                KeepReplaced(localFolder, text);
            return text != _onDisk;
        }

        private void KeepReplaced(string localFolder, string text)
        {
            string kept = ProbeDraft.PathFor(localFolder, scenePath) + ReplacedEnding + "." + Guid.NewGuid().ToString("N");
            ProbeJsonFile.Write(kept, text);
            ReplacedKept = true;
            UvtLog.Info($"Light probes: the areas of {scenePath} were changed in the project's files. Those known here before are kept in {kept}.");
        }

        // What the project lost of this scene's areas. gone: its file is not there, or was damaged, and nothing took its place;
        // fromOutside: its file is one this window did not write.
        private void FindLost(string localFolder, bool gone, bool fromOutside)
        {
            _lossUnread = gone;
            Try(() =>
            {
                string own = ProbeDraft.PathFor(localFolder, scenePath);
                if (gone)
                    OfferCopy(own);
                Lost = Kept(own + LostEnding);
                _lossUnread = false;
                if (!gone && Lost != null)
                    DropReturned(localFolder, own, fromOutside);
                // Answered, and the offer's file could not be deleted then.
                if (Lost != null && IsAnswered(Lost, own))
                {
                    Lost = null;
                    File.Delete(own + LostEnding);
                }
            }, "this computer's copy of the areas could not be read");
        }

        private void OfferCopy(string own)
        {
            string copy = own + CopyEnding;
            // Areas lost by a version that kept no copy: as they were when they moved from Library/ into the project.
            if (new[] { CopyEnding, LostEnding, AnsweredEnding }.All(ending => !File.Exists(own + ending)))
                copy = own + MovedEnding;
            var gone = Kept(copy);
            if (gone == null)
                return;
            if (IsAnswered(gone, own))
                return;
            // Lost twice with no answer between: they join those offered already.
            var lost = Kept(own + LostEnding) ?? new ProbeAreaSet { scenePath = scenePath };
            lost.Take(gone);
            lost.KeptAt = gone.KeptAt;
            lost.WriteLost(own);
            File.Delete(copy);
            LossFound = true;
            UvtLog.Warn($"Light probes: {gone.areas.Count} area(s) of {scenePath} are no longer in {ProjectFolder}. This computer still has them: "
                + "the Light Probes tab offers them back.");
        }

        // The user left every one of these areas before. One new among them, and the file they were lost with is offered whole.
        private bool IsAnswered(ProbeAreaSet gone, string own)
        {
            var answered = Kept(own + AnsweredEnding);
            return gone.areas.All(area => area.IsAsCalculationAdds || answered != null && answered.Has(area));
        }

        private void WriteLost(string own)
        {
            ProbeJsonFile.Write(own + LostEnding, JsonUtility.ToJson(this, true));
            File.SetLastWriteTimeUtc(own + LostEnding, KeptAt);
        }

        // Lost areas the project has again by another way (the branch with them, a file put back) are lost no more, whatever
        // becomes of them later. So are those that came back in a file from outside as someone changed them (a pull, a stash).
        private void DropReturned(string localFolder, string own, bool fromOutside)
        {
            var changed = Lost.areas.Where(area => fromOutside && !Has(area) && areas.Any(mine => AreOne(mine, area))).ToList();
            var returned = Lost.areas.Where(area => Has(area) || changed.Contains(area)).ToList();
            if (returned.Count == 0)
                return;
            if (!_copyBehind && changed.Any(area => !area.IsAsCalculationAdds))
                KeepReplaced(localFolder, TextAt(own + LostEnding));
            Lost.areas.RemoveAll(returned.Contains);
            // With the area of the hierarchy's rooms back, the project says what becomes of them.
            if (returned.Any(area => area.structure))
                Lost.structureByDefault = false;
            bool none = Lost.areas.All(area => area.IsAsCalculationAdds);
            if (!_copyBehind && none)
                File.Delete(own + LostEnding);
            else if (!_copyBehind)
                Lost.WriteLost(own);
            if (none)
                Lost = null;
        }

        // Two states of one area: its name and kind, and something of what it picks. The name alone is no sign: "Street 1" is
        // the first street of anyone.
        private static bool AreOne(ProbeArea a, ProbeArea b) => a.name == b.name && a.kind == b.kind
            && (a.objects.Any(item => b.objects.Any(other => other.id == item.id && other.path == item.path))
                || a.HasRule && a.namePrefix == b.namePrefix && a.tag == b.tag && a.layer == b.layer
                || a.boxes.Any(box => b.boxes.Any(other => other.center == box.center))
                || a.structure && b.structure);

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
