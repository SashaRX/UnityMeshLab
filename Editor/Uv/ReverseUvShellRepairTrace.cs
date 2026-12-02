using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// What one whole-island repair of Reverse UV did, for the log: the repair that
    /// held, the pieces native parameterization made of the island, how many of
    /// them were joined again and why the other seams stayed open. It records
    /// only; no repair or join reads it.
    /// </summary>
    internal sealed class ReverseUvShellRepairTrace
    {
        internal const string SharedCorners="shared corners moved",Planar="planar projection",
            Relaxed="relaxed in place",Native="native charts",NativeStitched="native charts, shared corners moved",
            NativeRelaxed="native charts, relaxed",Rim="rim rebuilt";

        internal const string NoReference="no matching ordinary Transfer reference",
            OrdinarySeam="a seam of ordinary Transfer or of its donors",
            NormalLimit="the faces turn past the normal limit",
            HeldOutside="the piece shares a UV point with faces outside it",
            EdgeScale="the edge's length differs too much between the pieces",
            FaceMetric="a face's stretch, winding or density would change",
            Collapse="a face would collapse",
            Overlap="the joined piece would overlap the island",
            Budget="the comparison budget ran out";

        /// <summary>The repair whose result was kept, one of the constants above.</summary>
        internal string repair;
        /// <summary>Pieces native parameterization made of the island; 0 when it was not needed.</summary>
        internal int nativePieces;
        /// <summary>Pieces joined to a larger one again.</summary>
        internal int joined;
        readonly Dictionary<string,int> refusals=new Dictionary<string,int>();

        /// <summary>The repair whose result is returned, with the pieces native parameterization made.</summary>
        internal void Keep(string kept,int pieces=0)
        {
            repair=kept;nativePieces=pieces;joined=0;refusals.Clear();
        }

        /// <summary>The rebuilt rim replaces the repair recorded before it, with its pieces and joins.</summary>
        internal void KeepRim()=>Keep(Rim);

        /// <summary>Every join restarts the search: only the last, refused pass says why seams stayed open.</summary>
        internal void BeginJoinPass()=>refusals.Clear();

        internal void Refuse(string reason)
        {
            refusals.TryGetValue(reason,out int count);
            refusals[reason]=count+1;
        }

        /// <summary>The open seam edges by why each was not joined, most frequent first; null when none was refused.</summary>
        internal string Refusals()
            =>refusals.Count==0?null:string.Join(", ",refusals.OrderByDescending(r=>r.Value)
                .ThenBy(r=>r.Key,StringComparer.Ordinal).Select(r=>$"{r.Value} × {r.Key}"));

        /// <summary>
        /// One repaired island: its face count and defect, the repair kept, and, when the
        /// island is left in several UV pieces, their face counts and the open seams' reasons.
        /// </summary>
        internal string Describe(int faces,string defect,IEnumerable<int> pieces)
        {
            var sizes=pieces.OrderByDescending(p=>p).ToArray();
            string line=$"{faces} faces ({defect}): {repair??"repaired"}";
            if(nativePieces>0) line+=$", {nativePieces} piece{(nativePieces==1?"":"s")}";
            if(repair==Native) line+=$", {joined} joined";
            if(sizes.Length<2) return line;
            const int listed=6;
            line+=$", left in {sizes.Length} pieces of {string.Join(" + ",sizes.Take(listed))}"
                +(sizes.Length>listed?$" + {sizes.Length-listed} smaller":"")+" faces";
            string open=Refusals();
            return open==null?line:line+"; open seam edges: "+open;
        }
    }
}
