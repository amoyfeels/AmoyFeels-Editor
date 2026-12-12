using Brutal.ImGuiApi;
using BFloat2 = Brutal.Numerics.float2;
using BFloat4 = Brutal.Numerics.float4;

namespace AmoyFeels.Editor;

/// <summary>
/// Studio themes and crisp OS system TTF font loading for AmoyFeels Editor.
/// </summary>
internal static class EditorTheme
{
    public static BFloat4 Accent { get; private set; } = new(0.220f, 0.816f, 0.769f, 1.00f);
    public static BFloat4 AccentDim { get; private set; } = new(0.145f, 0.560f, 0.525f, 1.00f);
    public static readonly BFloat4 Ok = new(0.290f, 0.871f, 0.502f, 1.00f);
    public static readonly BFloat4 Warn = new(1.000f, 0.706f, 0.329f, 1.00f);
    public static readonly BFloat4 Bad = new(0.973f, 0.443f, 0.443f, 1.00f);
    public static readonly BFloat4 Dim = new(0.540f, 0.630f, 0.745f, 1.00f);

    /// <summary>
    /// Loads a crisp OS TrueType UI font before the first frame (falls back cleanly to
    /// ImGui's built-in font if none of the standard system paths exist).
    /// </summary>
    public static void LoadSystemFont(float sizePixels = 15.5f)
    {
        string[] candidates = OperatingSystem.IsMacOS()
            ? [
                "/System/Library/Fonts/Supplemental/Arial.ttf",
                "/System/Library/Fonts/SFNS.ttf",
                "/System/Library/Fonts/SFNSText.ttf",
                "/Library/Fonts/Arial.ttf",
              ]
            : OperatingSystem.IsWindows()
                ? [
                    @"C:\Windows\Fonts\segoeui.ttf",
                    @"C:\Windows\Fonts\arial.ttf",
                  ]
                : [
                    "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
                    "/usr/share/fonts/TTF/DejaVuSans.ttf",
                    "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
                  ];

        var io = ImGui.GetIO();
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var font = io.Fonts.AddFontFromFileTTF($"{path}", sizePixels);
                if (!font.IsNull())
                {
                    io.FontDefault = font;
                    return;
                }
            }
            catch
            {
                // Try next candidate.
            }
        }
    }

    public static void Apply(EditorSettings settings)
    {
        var style = ImGui.GetStyle();
        style.FontScaleMain = Math.Clamp(settings.UiScale, 0.80f, 1.75f);

        var r = Math.Clamp(settings.WindowRounding, 0f, 12f);
        style.WindowRounding = r;
        style.ChildRounding = Math.Max(0f, r - 1f);
        style.FrameRounding = Math.Max(0f, r - 1f);
        style.PopupRounding = r;
        style.ScrollbarRounding = r;
        style.GrabRounding = Math.Max(0f, r - 2f);
        style.TabRounding = Math.Max(0f, r - 1f);
        style.WindowBorderSize = 1f;
        style.FrameBorderSize = 1f;
        style.TabBarBorderSize = 1f;
        // density pass: the reference (docked-grid) editors feel calm because chrome is
        // tight — small font, small paddings, thin scrollbar, no wasted rows
        style.WindowPadding = new BFloat2(7f, 6f);
        style.FramePadding = new BFloat2(5f, 3f);
        style.ItemSpacing = new BFloat2(6f, 4f);
        style.ItemInnerSpacing = new BFloat2(4f, 3f);
        style.IndentSpacing = 12f;
        style.ScrollbarSize = 11f;

        (BFloat4 bg, BFloat4 child, BFloat4 frame, BFloat4 border, BFloat4 acc, BFloat4 accDim) palette = settings.Theme switch
        {
            EditorThemeKind.ObsidianDark => (
                new BFloat4(0.082f, 0.086f, 0.098f, 1f),
                new BFloat4(0.063f, 0.067f, 0.078f, 1f),
                new BFloat4(0.125f, 0.133f, 0.153f, 1f),
                new BFloat4(0.200f, 0.212f, 0.243f, 1f),
                new BFloat4(0.220f, 0.816f, 0.769f, 1f),
                new BFloat4(0.145f, 0.560f, 0.525f, 1f)
            ),
            EditorThemeKind.MidnightSlate => (
                new BFloat4(0.067f, 0.075f, 0.118f, 1f),
                new BFloat4(0.051f, 0.059f, 0.094f, 1f),
                new BFloat4(0.110f, 0.125f, 0.192f, 1f),
                new BFloat4(0.180f, 0.204f, 0.306f, 1f),
                new BFloat4(0.486f, 0.612f, 1.000f, 1f),
                new BFloat4(0.320f, 0.420f, 0.740f, 1f)
            ),
            EditorThemeKind.WarmGraphite => (
                new BFloat4(0.106f, 0.102f, 0.098f, 1f),
                new BFloat4(0.082f, 0.078f, 0.075f, 1f),
                new BFloat4(0.157f, 0.149f, 0.141f, 1f),
                new BFloat4(0.247f, 0.235f, 0.220f, 1f),
                new BFloat4(0.961f, 0.686f, 0.310f, 1f),
                new BFloat4(0.680f, 0.460f, 0.180f, 1f)
            ),
            _ => ( // AmoyFeelsNavy
                new BFloat4(0.055f, 0.086f, 0.149f, 1f),
                new BFloat4(0.043f, 0.071f, 0.125f, 1f),
                new BFloat4(0.086f, 0.133f, 0.220f, 1f),
                new BFloat4(0.133f, 0.196f, 0.302f, 1f),
                new BFloat4(0.220f, 0.816f, 0.769f, 1f),
                new BFloat4(0.145f, 0.560f, 0.525f, 1f)
            ),
        };

        Accent = palette.acc;
        AccentDim = palette.accDim;

        var c = style.Colors;
        c[(int)ImGuiCol.Text] = new BFloat4(0.875f, 0.906f, 0.961f, 1.00f);
        c[(int)ImGuiCol.TextDisabled] = Dim;
        c[(int)ImGuiCol.WindowBg] = palette.bg;
        c[(int)ImGuiCol.ChildBg] = palette.child;
        c[(int)ImGuiCol.PopupBg] = new BFloat4(palette.bg.X + 0.02f, palette.bg.Y + 0.025f, palette.bg.Z + 0.035f, 0.98f);
        c[(int)ImGuiCol.Border] = palette.border;
        c[(int)ImGuiCol.BorderShadow] = new BFloat4(0f, 0f, 0f, 0f);
        c[(int)ImGuiCol.FrameBg] = palette.frame;
        c[(int)ImGuiCol.FrameBgHovered] = new BFloat4(palette.frame.X + 0.03f, palette.frame.Y + 0.045f, palette.frame.Z + 0.065f, 1f);
        c[(int)ImGuiCol.FrameBgActive] = new BFloat4(palette.frame.X + 0.06f, palette.frame.Y + 0.08f, palette.frame.Z + 0.11f, 1f);
        c[(int)ImGuiCol.TitleBg] = palette.child;
        c[(int)ImGuiCol.TitleBgActive] = new BFloat4(palette.bg.X + 0.01f, palette.bg.Y + 0.015f, palette.bg.Z + 0.02f, 1f);
        c[(int)ImGuiCol.TitleBgCollapsed] = new BFloat4(palette.child.X, palette.child.Y, palette.child.Z, 0.85f);
        c[(int)ImGuiCol.MenuBarBg] = new BFloat4(palette.bg.X + 0.01f, palette.bg.Y + 0.015f, palette.bg.Z + 0.02f, 1f);
        c[(int)ImGuiCol.ScrollbarBg] = new BFloat4(palette.child.X, palette.child.Y, palette.child.Z, 0.60f);
        c[(int)ImGuiCol.ScrollbarGrab] = palette.border;
        c[(int)ImGuiCol.ScrollbarGrabHovered] = new BFloat4(palette.border.X + 0.07f, palette.border.Y + 0.09f, palette.border.Z + 0.12f, 1f);
        c[(int)ImGuiCol.ScrollbarGrabActive] = AccentDim;
        c[(int)ImGuiCol.CheckMark] = Accent;
        c[(int)ImGuiCol.SliderGrab] = AccentDim;
        c[(int)ImGuiCol.SliderGrabActive] = Accent;
        c[(int)ImGuiCol.Button] = palette.frame;
        c[(int)ImGuiCol.ButtonHovered] = new BFloat4(palette.frame.X + 0.05f, palette.frame.Y + 0.075f, palette.frame.Z + 0.11f, 1f);
        c[(int)ImGuiCol.ButtonActive] = AccentDim;
        c[(int)ImGuiCol.Header] = new BFloat4(palette.frame.X + 0.02f, palette.frame.Y + 0.03f, palette.frame.Z + 0.04f, 1f);
        c[(int)ImGuiCol.HeaderHovered] = new BFloat4(palette.frame.X + 0.05f, palette.frame.Y + 0.075f, palette.frame.Z + 0.11f, 1f);
        c[(int)ImGuiCol.HeaderActive] = new BFloat4(AccentDim.X, AccentDim.Y, AccentDim.Z, 0.85f);
        c[(int)ImGuiCol.Separator] = palette.border;
        c[(int)ImGuiCol.SeparatorHovered] = AccentDim;
        c[(int)ImGuiCol.SeparatorActive] = Accent;
        c[(int)ImGuiCol.Tab] = palette.child;
        c[(int)ImGuiCol.TabHovered] = new BFloat4(palette.frame.X + 0.04f, palette.frame.Y + 0.06f, palette.frame.Z + 0.09f, 1f);
        c[(int)ImGuiCol.TabSelected] = palette.frame;
        c[(int)ImGuiCol.TabSelectedOverline] = Accent;
        c[(int)ImGuiCol.TabDimmed] = palette.child;
        c[(int)ImGuiCol.TabDimmedSelected] = palette.bg;
        c[(int)ImGuiCol.DockingPreview] = new BFloat4(Accent.X, Accent.Y, Accent.Z, 0.45f);
        c[(int)ImGuiCol.DockingEmptyBg] = palette.child;
        c[(int)ImGuiCol.PlotLines] = Accent;
        c[(int)ImGuiCol.PlotLinesHovered] = Warn;
        c[(int)ImGuiCol.TableHeaderBg] = palette.frame;
        c[(int)ImGuiCol.TableBorderStrong] = palette.border;
        c[(int)ImGuiCol.TableBorderLight] = new BFloat4(palette.border.X, palette.border.Y, palette.border.Z, 0.75f);
        c[(int)ImGuiCol.TableRowBg] = new BFloat4(0f, 0f, 0f, 0f);
        c[(int)ImGuiCol.TableRowBgAlt] = new BFloat4(palette.frame.X, palette.frame.Y, palette.frame.Z, 0.35f);
    }
}
