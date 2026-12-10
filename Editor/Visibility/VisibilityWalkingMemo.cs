// VisibilityWalkingMemo.cs — the answers of the walking read's slow tests, kept across reads: whether a built triangle
// touches the level's walking (the rooms behind doors joined, VisibilityScene.Joined) and whether a piece is reached by
// parkour from a set of floors (VisibilityScene.Climbed). Each answer hangs only on what lies near what was tested: the
// tested triangles, the floors within reach, the walls within reach (wall tests run between points that close). It is
// kept under the hash of the three (VisibilityCellHashes.Around) and the settings that bear on it, so a read after an edit
// makes again only the tests near what changed: a NavMesh rebuilt on its changed tiles alone (ProbeNavMeshBuild) gives
// the same triangles elsewhere, and the same walls there give the same hashes. Kept in memory for the session, any
// thread; dropped whole when it grows past MostAnswers.

using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SashaRX.UnityMeshLab
{
    internal static class VisibilityWalkingMemo
    {
        internal readonly struct Key : IEquatable<Key>
        {
            readonly ulong what, floors, walls;

            internal Key(ulong what, ulong floors, ulong walls)
            {
                this.what = what;
                this.floors = floors;
                this.walls = walls;
            }

            public bool Equals(Key other) => what == other.what && floors == other.floors && walls == other.walls;
            public override bool Equals(object obj) => obj is Key other && Equals(other);
            public override int GetHashCode() => (int)VisibilityCellHashes.Mix(what ^ floors * 31 ^ walls * 131);
        }

        const int MostAnswers = 1 << 21;

        static readonly ConcurrentDictionary<Key, byte> Answers = new ConcurrentDictionary<Key, byte>();
        static long found, made;

        /// <summary>Answers taken from the memo since the count was last read (Take), and answers made anew.</summary>
        internal static long Found => Interlocked.Read(ref found);
        internal static long Made => Interlocked.Read(ref made);

        /// <summary>How many answers are kept.</summary>
        internal static int Count => Answers.Count;

        /// <summary>The answer kept for the key, if any. Any thread.</summary>
        internal static bool TryGet(in Key key, out byte answer)
        {
            if (Answers.TryGetValue(key, out answer))
            {
                Interlocked.Increment(ref found);
                return true;
            }
            return false;
        }

        /// <summary>Keeps an answer made. Any thread.</summary>
        internal static void Put(in Key key, byte answer)
        {
            Interlocked.Increment(ref made);
            if (Answers.Count >= MostAnswers) Answers.Clear();
            Answers[key] = answer;
        }

        /// <summary>The counts since the last call (for the read's report), and starts them again.</summary>
        internal static (long found, long made) Take() => (Interlocked.Exchange(ref found, 0), Interlocked.Exchange(ref made, 0));

        /// <summary>Forgets every answer (tests).</summary>
        internal static void Clear()
        {
            Answers.Clear();
            Take();
        }
    }
}
