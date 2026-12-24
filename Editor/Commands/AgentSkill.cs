// AgentSkill.cs — the instructions an AI agent reads to work with Mesh Lab, put where the agents of a project look for
// them: Claude Code under .claude/skills/, Codex and others under .agents/skills/. A package's own folder is searched by
// none of them, so a person puts the file into the project with a button (Project Settings ▸ Mesh Lab ▸ AI Agents).
//
// The file is Documentation~/Guide/agents/mesh-lab/SKILL.md, shipped with the package. It holds the way in and the
// rules; what the commands are the agent asks of the package itself (MeshLabAgent.Run("help")), so the copy in a project
// goes out of date only when the way in changes.

using System;
using System.IO;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static class AgentSkill
    {
        internal enum State { Missing, Differs, Current }

        const string File = "SKILL.md";

        /// <summary>The folders the file goes to, from the project's folder.</summary>
        internal static readonly string[] Folders = { ".claude/skills/mesh-lab", ".agents/skills/mesh-lab" };

        /// <summary>The file as this version of the package has it; null when the copy of the package has no guide.</summary>
        internal static string Source
        {
            get
            {
                string path = GuideLibrary.Root == null ? null : Path.Combine(GuideLibrary.Root, "agents", "mesh-lab", File);
                return path != null && System.IO.File.Exists(path) ? path : null;
            }
        }

        /// <summary>
        /// How the copies in <paramref name="project"/> stand: differing when one is another version's or was edited, also
        /// where the other folder has none (it would be written over), missing when a folder has none.
        /// </summary>
        internal static State StateIn(string project, string source)
        {
            string text = Text(source);
            var copies = Folders.Select(folder => Path.Combine(project, folder, File)).ToList();
            var there = copies.Where(System.IO.File.Exists).ToList();
            if (there.Any(copy => Text(copy) != text)) return State.Differs;
            return there.Count == copies.Count ? State.Current : State.Missing;
        }

        // Version control may give a project's files other line ends than the package's.
        static string Text(string path) => System.IO.File.ReadAllText(path).Replace("\r\n", "\n");

        /// <summary>Writes the file into both folders of <paramref name="project"/>, over what is there; the error in words, or null.</summary>
        internal static string Install(string project, string source)
        {
            try
            {
                string text = Text(source);
                foreach (string folder in Folders)
                {
                    Directory.CreateDirectory(Path.Combine(project, folder));
                    WholeFile.WriteAllText(Path.Combine(project, folder, File), text);
                }
                return null;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                return error.Message;
            }
        }
    }
}
