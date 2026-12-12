using Brutal.ImGuiApi;
using BFloat2 = Brutal.Numerics.float2;
using BFloat4 = Brutal.Numerics.float4;

namespace AmoyFeels.Editor;

/// <summary>
/// AmoyFeels Studio dark theme — deep slate navy surfaces with crisp teal accents.
/// </summary>
internal static class EditorTheme
{
    public static readonly BFloat4 Accent = new(0.220f, 0.816f, 0.769f, 1.00f);      // #38d0c4
    public static readonly BFloat4 AccentDim = new(0.145f, 0.560f, 0.525f, 1.00f);
    public static readonly BFloat4 Ok = new(0.290f, 0.871f, 0.502f, 1.00f);          // #4ade80
    public static readonly BFloat4 Warn = new(1.000f, 0.706f, 0.329f, 1.00f);        // #ffb454
    public static readonly BFloat4 Bad = new(0.973f, 0.443f, 0.443f, 1.00f);         // #f87171
    public static readonly BFloat4 Dim = new(0.518f, 0.608f, 0.722f, 1.00f);         // #849bb8

    public static void Apply()
    {
        var style = ImGui.GetStyle();
        style.WindowRounding = 6f;
        style.ChildRounding = 5f;
        style.FrameRounding = 5f;
        style.PopupRounding = 6f;
        style.ScrollbarRounding = 6f;
        style.GrabRounding = 4f;
        style.TabRounding = 5f;
        style.WindowBorderSize = 1f;
        style.FrameBorderSize = 1f;
        style.TabBarBorderSize = 1f;
        style.WindowPadding = new BFloat2(10f, 8f);
        style.FramePadding = new BFloat2(8f, 4f);
        style.ItemSpacing = new BFloat2(8f, 6f);
        style.IndentSpacing = 16f;

        var c = style.Colors;
        c[(int)ImGuiCol.Text] = new BFloat4(0.847f, 0.890f, 0.961f, 1.00f);
        c[(int)ImGuiCol.TextDisabled] = Dim;
        c[(int)ImGuiCol.WindowBg] = new BFloat4(0.055f, 0.086f, 0.149f, 1.00f);       // #0e1626
        c[(int)ImGuiCol.ChildBg] = new BFloat4(0.043f, 0.071f, 0.125f, 1.00f);        // #0b1220
        c[(int)ImGuiCol.PopupBg] = new BFloat4(0.075f, 0.114f, 0.192f, 0.98f);
        c[(int)ImGuiCol.Border] = new BFloat4(0.133f, 0.196f, 0.302f, 1.00f);         // #22324d
        c[(int)ImGuiCol.BorderShadow] = new BFloat4(0f, 0f, 0f, 0f);
        c[(int)ImGuiCol.FrameBg] = new BFloat4(0.086f, 0.133f, 0.220f, 1.00f);        // #162238
        c[(int)ImGuiCol.FrameBgHovered] = new BFloat4(0.118f, 0.180f, 0.294f, 1.00f);
        c[(int)ImGuiCol.FrameBgActive] = new BFloat4(0.149f, 0.227f, 0.365f, 1.00f);
        c[(int)ImGuiCol.TitleBg] = new BFloat4(0.043f, 0.071f, 0.125f, 1.00f);
        c[(int)ImGuiCol.TitleBgActive] = new BFloat4(0.063f, 0.098f, 0.161f, 1.00f);
        c[(int)ImGuiCol.TitleBgCollapsed] = new BFloat4(0.043f, 0.071f, 0.125f, 0.85f);
        c[(int)ImGuiCol.MenuBarBg] = new BFloat4(0.063f, 0.098f, 0.161f, 1.00f);
        c[(int)ImGuiCol.ScrollbarBg] = new BFloat4(0.043f, 0.071f, 0.125f, 0.60f);
        c[(int)ImGuiCol.ScrollbarGrab] = new BFloat4(0.165f, 0.243f, 0.369f, 1.00f);
        c[(int)ImGuiCol.ScrollbarGrabHovered] = new BFloat4(0.220f, 0.325f, 0.486f, 1.00f);
        c[(int)ImGuiCol.ScrollbarGrabActive] = AccentDim;
        c[(int)ImGuiCol.CheckMark] = Accent;
        c[(int)ImGuiCol.SliderGrab] = AccentDim;
        c[(int)ImGuiCol.SliderGrabActive] = Accent;
        c[(int)ImGuiCol.Button] = new BFloat4(0.094f, 0.145f, 0.239f, 1.00f);
        c[(int)ImGuiCol.ButtonHovered] = new BFloat4(0.145f, 0.224f, 0.357f, 1.00f);
        c[(int)ImGuiCol.ButtonActive] = AccentDim;
        c[(int)ImGuiCol.Header] = new BFloat4(0.106f, 0.165f, 0.271f, 1.00f);
        c[(int)ImGuiCol.HeaderHovered] = new BFloat4(0.145f, 0.227f, 0.365f, 1.00f);
        c[(int)ImGuiCol.HeaderActive] = new BFloat4(0.157f, 0.431f, 0.424f, 0.85f);
        c[(int)ImGuiCol.Separator] = new BFloat4(0.133f, 0.196f, 0.302f, 1.00f);
        c[(int)ImGuiCol.SeparatorHovered] = AccentDim;
        c[(int)ImGuiCol.SeparatorActive] = Accent;
        c[(int)ImGuiCol.Tab] = new BFloat4(0.063f, 0.098f, 0.161f, 1.00f);
        c[(int)ImGuiCol.TabHovered] = new BFloat4(0.129f, 0.200f, 0.325f, 1.00f);
        c[(int)ImGuiCol.TabSelected] = new BFloat4(0.094f, 0.149f, 0.247f, 1.00f);
        c[(int)ImGuiCol.TabSelectedOverline] = Accent;
        c[(int)ImGuiCol.TabDimmed] = new BFloat4(0.051f, 0.078f, 0.133f, 1.00f);
        c[(int)ImGuiCol.TabDimmedSelected] = new BFloat4(0.078f, 0.122f, 0.200f, 1.00f);
        c[(int)ImGuiCol.DockingPreview] = new BFloat4(0.220f, 0.816f, 0.769f, 0.45f);
        c[(int)ImGuiCol.DockingEmptyBg] = new BFloat4(0.039f, 0.063f, 0.110f, 1.00f);
        c[(int)ImGuiCol.PlotLines] = Accent;
        c[(int)ImGuiCol.PlotLinesHovered] = Warn;
        c[(int)ImGuiCol.TableHeaderBg] = new BFloat4(0.086f, 0.133f, 0.220f, 1.00f);
        c[(int)ImGuiCol.TableBorderStrong] = new BFloat4(0.133f, 0.196f, 0.302f, 1.00f);
        c[(int)ImGuiCol.TableBorderLight] = new BFloat4(0.106f, 0.157f, 0.243f, 0.80f);
        c[(int)ImGuiCol.TableRowBg] = new BFloat4(0f, 0f, 0f, 0f);
        c[(int)ImGuiCol.TableRowBgAlt] = new BFloat4(0.071f, 0.110f, 0.180f, 0.45f);
    }
}
