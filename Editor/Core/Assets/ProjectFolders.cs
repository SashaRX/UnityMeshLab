using System.IO;
using UnityEngine;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Where Mesh Lab keeps what is the editor's and no asset of the project (drafts, reports, results kept between sessions).
    /// Main thread: Unity gives the project's place there alone, so a worker is handed the path.
    /// </summary>
    internal static class ProjectFolders
    {
        /// <summary>The full path of a folder of the package's under Library/MeshLab. Not made here.</summary>
        internal static string Library(string name) => Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/MeshLab", name));
    }
}
