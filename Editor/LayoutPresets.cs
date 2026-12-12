using Brutal.ImGuiApi;

namespace AmoyFeels.Editor;

/// <summary>
/// Programmatic Unity/Unreal/Cocos-style Dear ImGui Docking layout presets using
/// <c>ImGui.Internal.DockBuilder*</c>. Runs automatically on first launch and whenever
/// the user picks a preset from the Layout menu or Editor Settings.
/// </summary>
internal static class LayoutPresets
{
    public static void Apply(ImGuiID dockspaceId, LayoutPresetKind preset)
    {
        var vp = ImGui.GetMainViewport();

        ImGui.Internal.DockBuilderRemoveNode(dockspaceId);
        ImGui.Internal.DockBuilderAddNode(dockspaceId, ImGuiDockNodeFlags.None);
        ImGui.Internal.DockBuilderSetNodePos(dockspaceId, vp.WorkPos);
        ImGui.Internal.DockBuilderSetNodeSize(dockspaceId, vp.WorkSize);

        switch (preset)
        {
            case LayoutPresetKind.PlayFocus:
                BuildPlayFocus(dockspaceId);
                break;
            case LayoutPresetKind.Compact:
                BuildCompact(dockspaceId);
                break;
            case LayoutPresetKind.ProjectsHub:
                BuildProjectsHub(dockspaceId);
                break;
            case LayoutPresetKind.Studio:
            default:
                BuildStudio(dockspaceId);
                break;
        }

        ImGui.Internal.DockBuilderFinish(dockspaceId);
    }

    private static void BuildStudio(ImGuiID root)
    {
        // Unity / Cocos classic 4-zone layout:
        // Left (21%): Hierarchy (top 52%) + Projects & SDK (bottom 48%)
        // Right (23%): Inspector + Editor Settings + Build & Ship
        // Bottom (25%): Console + Project Files
        // Center: Game View + Profiler
        ImGui.Internal.DockBuilderSplitNode(root, ImGuiDir.Down, 0.25f, out var bottomId, out var topId);
        ImGui.Internal.DockBuilderSplitNode(topId, ImGuiDir.Left, 0.21f, out var leftId, out var midRightId);
        ImGui.Internal.DockBuilderSplitNode(midRightId, ImGuiDir.Right, 0.27f, out var rightId, out var centerId);
        ImGui.Internal.DockBuilderSplitNode(leftId, ImGuiDir.Down, 0.48f, out var leftBottomId, out var leftTopId);

        ImGui.Internal.DockBuilderDockWindow("Hierarchy", leftTopId);
        ImGui.Internal.DockBuilderDockWindow("Projects & SDK", leftBottomId);

        ImGui.Internal.DockBuilderDockWindow("Game View", centerId);
        ImGui.Internal.DockBuilderDockWindow("Profiler", centerId);

        ImGui.Internal.DockBuilderDockWindow("Inspector", rightId);
        ImGui.Internal.DockBuilderDockWindow("Editor Settings", rightId);
        ImGui.Internal.DockBuilderDockWindow("Build & Ship", rightId);

        ImGui.Internal.DockBuilderDockWindow("Console", bottomId);
        ImGui.Internal.DockBuilderDockWindow("Project Files", bottomId);
    }

    private static void BuildPlayFocus(ImGuiID root)
    {
        // Wide Game View (74%) + Right split (Hierarchy top / Inspector bottom) + slim Bottom Console/Profiler
        ImGui.Internal.DockBuilderSplitNode(root, ImGuiDir.Down, 0.20f, out var bottomId, out var topId);
        ImGui.Internal.DockBuilderSplitNode(topId, ImGuiDir.Right, 0.26f, out var rightId, out var centerId);
        ImGui.Internal.DockBuilderSplitNode(rightId, ImGuiDir.Down, 0.58f, out var rightBottomId, out var rightTopId);

        ImGui.Internal.DockBuilderDockWindow("Game View", centerId);
        ImGui.Internal.DockBuilderDockWindow("Hierarchy", rightTopId);
        ImGui.Internal.DockBuilderDockWindow("Projects & SDK", rightTopId);

        ImGui.Internal.DockBuilderDockWindow("Inspector", rightBottomId);
        ImGui.Internal.DockBuilderDockWindow("Editor Settings", rightBottomId);
        ImGui.Internal.DockBuilderDockWindow("Build & Ship", rightBottomId);

        ImGui.Internal.DockBuilderDockWindow("Console", bottomId);
        ImGui.Internal.DockBuilderDockWindow("Profiler", bottomId);
        ImGui.Internal.DockBuilderDockWindow("Project Files", bottomId);
    }

    private static void BuildCompact(ImGuiID root)
    {
        // 2-Column Laptop Layout: Left 65% (Game View top / Console+Files bottom), Right 35% tabbed tools
        ImGui.Internal.DockBuilderSplitNode(root, ImGuiDir.Right, 0.35f, out var rightId, out var leftId);
        ImGui.Internal.DockBuilderSplitNode(leftId, ImGuiDir.Down, 0.28f, out var leftBottomId, out var leftTopId);

        ImGui.Internal.DockBuilderDockWindow("Game View", leftTopId);
        ImGui.Internal.DockBuilderDockWindow("Console", leftBottomId);
        ImGui.Internal.DockBuilderDockWindow("Project Files", leftBottomId);

        ImGui.Internal.DockBuilderDockWindow("Inspector", rightId);
        ImGui.Internal.DockBuilderDockWindow("Hierarchy", rightId);
        ImGui.Internal.DockBuilderDockWindow("Projects & SDK", rightId);
        ImGui.Internal.DockBuilderDockWindow("Profiler", rightId);
        ImGui.Internal.DockBuilderDockWindow("Editor Settings", rightId);
        ImGui.Internal.DockBuilderDockWindow("Build & Ship", rightId);
    }

    private static void BuildProjectsHub(ImGuiID root)
    {
        // Clean Project Manager & Shipping view
        ImGui.Internal.DockBuilderSplitNode(root, ImGuiDir.Down, 0.28f, out var bottomId, out var topId);
        ImGui.Internal.DockBuilderSplitNode(topId, ImGuiDir.Right, 0.36f, out var rightId, out var centerId);

        ImGui.Internal.DockBuilderDockWindow("Projects & SDK", centerId);
        ImGui.Internal.DockBuilderDockWindow("Game View", centerId);
        ImGui.Internal.DockBuilderDockWindow("Build & Ship", rightId);
        ImGui.Internal.DockBuilderDockWindow("Editor Settings", rightId);
        ImGui.Internal.DockBuilderDockWindow("Inspector", rightId);
        ImGui.Internal.DockBuilderDockWindow("Hierarchy", rightId);
        ImGui.Internal.DockBuilderDockWindow("Profiler", rightId);

        ImGui.Internal.DockBuilderDockWindow("Console", bottomId);
        ImGui.Internal.DockBuilderDockWindow("Project Files", bottomId);
    }

    public static string Label(LayoutPresetKind preset) => preset switch
    {
        LayoutPresetKind.Studio => "Studio (Default)",
        LayoutPresetKind.PlayFocus => "Play Focus",
        LayoutPresetKind.Compact => "Compact (2-Column)",
        LayoutPresetKind.ProjectsHub => "Projects Hub",
        _ => preset.ToString(),
    };
}
