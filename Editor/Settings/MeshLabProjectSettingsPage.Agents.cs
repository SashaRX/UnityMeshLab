// MeshLabProjectSettingsPage.Agents.cs — the part of the page for AI agents that work in the project (Codex, Claude
// Code): whether their instructions are in it (AgentSkill), and the button that puts them there. How the copies stand is
// read when the page is shown and after the button, never while drawing.

using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    internal static partial class MeshLabProjectSettingsPage
    {
        // Null until it is read; kept while the page is shown.
        static AgentSkill.State? agents;
        static string agentsSource;

        static string ProjectFolder => System.IO.Path.GetDirectoryName(Application.dataPath);

        static void ForgetAgents()
        {
            agents = null;
            agentsSource = null;
        }

        static AgentSkill.State AgentsState()
        {
            if (agents.HasValue) return agents.Value;
            agentsSource = AgentSkill.Source;
            agents = agentsSource == null ? AgentSkill.State.Missing : AgentSkill.StateIn(ProjectFolder, agentsSource);
            return agents.Value;
        }

        static string AgentsInAWord() => AgentsState() == AgentSkill.State.Current ? "instructions in the project"
            : AgentsState() == AgentSkill.State.Differs ? "instructions of another version" : "no instructions in the project";

        static void DrawAgents() => Part(Agents, "AI Agents", AgentsInAWord, () =>
        {
            UiStatus.Note("For an AI agent that works in this project, such as Codex or Claude Code. With the instructions in the project it knows what Mesh Lab does and how to run it: "
                + "it checks models, shows what Prepare would change and, once you agree, prepares them.");
            var state = AgentsState();
            string where = string.Join(" and ", AgentSkill.Folders);
            if (state == AgentSkill.State.Current) UiStatus.Line(UiState.Ok, "The instructions are in the project.", "In " + where + ".");
            else if (state == AgentSkill.State.Differs) UiStatus.Line(UiState.Warning, "The instructions in the project are not this version's.",
                "They came with another version of Mesh Lab, or were edited. The button puts this version's in their place. In " + where + ".");
            string off = agentsSource == null ? "This copy of the package has no guide, where the instructions are."
                : state == AgentSkill.State.Current ? "They are in the project already, as this version has them." : null;
            using (new GUILayout.HorizontalScope())
            {
                if (UiActions.Button("Add Agent Instructions",
                        $"Writes the file SKILL.md into {where} of this project. Commit both, so that the whole team's agents have them.", blockedBy: off))
                    UiLater.Run(AddAgentInstructions);
                GUILayout.FlexibleSpace();
            }
            UiStatus.Note("The agent also needs a way to run C# in the open editor: Unity's own command line, or an MCP server for Unity. The guide's page \"AI agents\" says how to set it up.");
        });

        static void AddAgentInstructions()
        {
            if (AgentsState() == AgentSkill.State.Differs && !UiDialogs.Ask("Replace the Agent Instructions",
                    "The instructions in the project came with another version of Mesh Lab, or were edited. Replace them with this version's? There is no Undo.", "Replace", "Cancel"))
                return;
            string error = AgentSkill.Install(ProjectFolder, agentsSource);
            if (error == null) UvtLog.Info($"[Agents] the instructions were written into {string.Join(" and ", AgentSkill.Folders)}");
            else UvtLog.Error($"[Agents] the instructions were not written: {error}");
            ForgetAgents();
        }
    }
}
