using UnityEngine;
using UnityEditor;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Centralized logger with verbosity levels and per-category mute mask.
    /// Stored in EditorPrefs per-user; a batch run (CI, Prepare from the command line) neither reads nor writes them:
    /// it logs at the defaults, since EditorPrefs are shared by every editor of the user running beside it.
    /// </summary>
    public static class UvtLog
    {
        public enum Level { Off = 0, Error = 1, Warning = 2, Info = 3, Verbose = 4 }

        // Categories map to subsystems of the Lightmap UV pipeline. Bit index = (int)Category.
        [System.Flags]
        public enum Category
        {
            General      = 1 << 0,
            SymSplit     = 1 << 1,
            Repack       = 1 << 2,
            Match        = 1 << 3,
            Dedup        = 1 << 4,
            Overlap      = 1 << 5,
            Topology     = 1 << 6,
            Validation   = 1 << 7,
            Export       = 1 << 8,
            Benchmark    = 1 << 9,
            TransferDiag = 1 << 10,
            RemeshDiag  = 1 << 11,

            All = General | SymSplit | Repack | Match | Dedup | Overlap | Topology | Validation | Export | Benchmark | TransferDiag | RemeshDiag,
        }

        const string LevelPrefKey = "UnityMeshLab_LogLevel";
        const string MaskPrefKey  = "UnityMeshLab_LogCategoryMask";
        const string Prefix       = "[MeshLab]";

        static Level? _cachedLevel;
        static int?   _cachedMask;

        static bool Kept => !Application.isBatchMode;

        // EditorPrefs is main-thread-only, but the caches above are filled lazily and the
        // first log can come from a Task.Run worker (the remesh/bake pipeline). Touch both
        // getters once on the main thread at load so workers only ever read the cache.
        [InitializeOnLoadMethod]
        static void WarmPrefsCaches()
        {
            _ = Current;
            _ = EnabledCategories;
        }

        public static Level Current
        {
            get
            {
                if (!_cachedLevel.HasValue)
                    _cachedLevel = Kept ? (Level)EditorPrefs.GetInt(LevelPrefKey, (int)Level.Info) : Level.Info;
                return _cachedLevel.Value;
            }
            set
            {
                _cachedLevel = value;
                if (Kept) EditorPrefs.SetInt(LevelPrefKey, (int)value);
            }
        }

        /// <summary>Bitmask of enabled categories. Disabled categories are silenced regardless of Level.</summary>
        public static Category EnabledCategories
        {
            get
            {
                if (!_cachedMask.HasValue)
                    _cachedMask = Kept ? EditorPrefs.GetInt(MaskPrefKey, (int)Category.All) : (int)Category.All;
                return (Category)_cachedMask.Value;
            }
            set
            {
                _cachedMask = (int)value;
                if (Kept) EditorPrefs.SetInt(MaskPrefKey, (int)value);
            }
        }

        public static bool IsCategoryEnabled(Category c) => (EnabledCategories & c) != 0;

        public static void SetCategoryEnabled(Category c, bool enabled)
        {
            var mask = EnabledCategories;
            if (enabled) mask |= c;
            else         mask &= ~c;
            EnabledCategories = mask;
        }

        static string Tag(Category c) => $"{Prefix}[{c}] ";

        // ── Category-tagged overloads ──

        public static void Error(Category c, string msg)
        {
            if (Current >= Level.Error && IsCategoryEnabled(c))
                Debug.LogError(Tag(c) + msg);
        }

        public static void Warn(Category c, string msg)
        {
            if (Current >= Level.Warning && IsCategoryEnabled(c))
                Debug.LogWarning(Tag(c) + msg);
        }

        /// <summary>A warning about one object: a click on the Console entry shows it.</summary>
        public static void Warn(string msg, UnityEngine.Object context)
        {
            if (Current >= Level.Warning && IsCategoryEnabled(Category.General))
                Debug.LogWarning(Tag(Category.General) + msg, context);
        }

        public static void Info(Category c, string msg)
        {
            if (Current >= Level.Info && IsCategoryEnabled(c))
                Debug.Log(Tag(c) + msg);
        }

        public static void Verbose(Category c, string msg)
        {
            if (Current >= Level.Verbose && IsCategoryEnabled(c))
                Debug.Log(Tag(c) + msg);
        }

        // ── Legacy overloads (default to Category.General) ──

        public static void Error  (string msg) => Error  (Category.General, msg);
        public static void Warn   (string msg) => Warn   (Category.General, msg);
        public static void Info   (string msg) => Info   (Category.General, msg);
        public static void Verbose(string msg) => Verbose(Category.General, msg);
    }
}
