using Brutal.ImGuiApi;
using BFloat2 = Brutal.Numerics.float2;
using BFloat4 = Brutal.Numerics.float4;

namespace AmoyFeels.Editor;

/// <summary>
/// Studio themes and crisp OS system TTF font loading for AmoyFeels Editor.
/// </summary>
internal static class EditorTheme
{
    public static BFloat4 Accent { get; private set; } = new(0.357f, 0.569f, 0.639f, 1.00f);   // #5B91A3
    public static BFloat4 AccentDim { get; private set; } = new(0.200f, 0.314f, 0.380f, 1.00f);   // #335061
    public static readonly BFloat4 Ok = new(0.455f, 0.776f, 0.616f, 1.00f);   // #74C69D
    public static readonly BFloat4 Warn = new(0.914f, 0.769f, 0.416f, 1.00f);   // #E9C46A
    public static readonly BFloat4 Bad = new(0.906f, 0.435f, 0.318f, 1.00f);   // #E76F51
    public static readonly BFloat4 Dim = new(0.510f, 0.596f, 0.608f, 1.00f);   // #82989B — 5.7:1 on bg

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
            _ => ( // AmoyFeelsNavy — brand palette: #131B2B #2F4A63 #5B91A3 #CFEAE0
                new BFloat4(0.0745f, 0.1059f, 0.1686f, 1f),   // bg    #131B2B
                new BFloat4(0.0549f, 0.0824f, 0.1294f, 1f),   // child #0E1521 (bg x 0.82)
                new BFloat4(0.1843f, 0.2902f, 0.3882f, 1f),   // frame #2F4A63
                new BFloat4(0.2706f, 0.4392f, 0.5137f, 1f),   // border #457083 (3.2:1 on bg)
                new BFloat4(0.3569f, 0.5686f, 0.6392f, 1f),   // accent #5B91A3
                new BFloat4(0.2000f, 0.3137f, 0.3804f, 1f)    // accentDim #335061
            ),
        };

        Accent = palette.acc;
        AccentDim = palette.accDim;

        var c = style.Colors;
        c[(int)ImGuiCol.Text] = new BFloat4(0.812f, 0.918f, 0.878f, 1.00f);   // #CFEAE0
        c[(int)ImGuiCol.TextDisabled] = Dim;
        c[(int)ImGuiCol.WindowBg] = palette.bg;
        c[(int)ImGuiCol.ChildBg] = palette.child;
        c[(int)ImGuiCol.PopupBg] = new BFloat4(palette.bg.X + 0.016f, palette.bg.Y + 0.020f, palette.bg.Z + 0.028f, 0.98f);
        c[(int)ImGuiCol.Border] = palette.border;
        c[(int)ImGuiCol.BorderShadow] = new BFloat4(0f, 0f, 0f, 0f);
        c[(int)ImGuiCol.FrameBg] = palette.frame;
        c[(int)ImGuiCol.FrameBgHovered] = new BFloat4(palette.frame.X + 0.024f, palette.frame.Y + 0.034f, palette.frame.Z + 0.050f, 1f);
        c[(int)ImGuiCol.FrameBgActive] = new BFloat4(palette.frame.X + 0.048f, palette.frame.Y + 0.066f, palette.frame.Z + 0.096f, 1f);
        c[(int)ImGuiCol.TitleBg] = palette.child;
        c[(int)ImGuiCol.TitleBgActive] = new BFloat4(palette.bg.X + 0.008f, palette.bg.Y + 0.012f, palette.bg.Z + 0.018f, 1f);
        c[(int)ImGuiCol.TitleBgCollapsed] = new BFloat4(palette.child.X, palette.child.Y, palette.child.Z, 0.85f);
        c[(int)ImGuiCol.MenuBarBg] = new BFloat4(palette.bg.X + 0.008f, palette.bg.Y + 0.012f, palette.bg.Z + 0.018f, 1f);
        c[(int)ImGuiCol.ScrollbarBg] = new BFloat4(palette.child.X, palette.child.Y, palette.child.Z, 0.60f);
        c[(int)ImGuiCol.ScrollbarGrab] = palette.border;
        c[(int)ImGuiCol.ScrollbarGrabHovered] = new BFloat4(palette.border.X + 0.05f, palette.border.Y + 0.065f, palette.border.Z + 0.085f, 1f);
        c[(int)ImGuiCol.ScrollbarGrabActive] = AccentDim;
        c[(int)ImGuiCol.CheckMark] = Accent;
        c[(int)ImGuiCol.SliderGrab] = AccentDim;
        c[(int)ImGuiCol.SliderGrabActive] = Accent;
        c[(int)ImGuiCol.Button] = palette.frame;
        c[(int)ImGuiCol.ButtonHovered] = new BFloat4(palette.frame.X + 0.040f, palette.frame.Y + 0.055f, palette.frame.Z + 0.080f, 1f);
        c[(int)ImGuiCol.ButtonActive] = AccentDim;
        c[(int)ImGuiCol.Header] = new BFloat4(palette.frame.X + 0.016f, palette.frame.Y + 0.024f, palette.frame.Z + 0.034f, 1f);
        c[(int)ImGuiCol.HeaderHovered] = new BFloat4(palette.frame.X + 0.040f, palette.frame.Y + 0.055f, palette.frame.Z + 0.080f, 1f);
        c[(int)ImGuiCol.HeaderActive] = new BFloat4(AccentDim.X, AccentDim.Y, AccentDim.Z, 0.85f);
        c[(int)ImGuiCol.Separator] = palette.border;
        c[(int)ImGuiCol.SeparatorHovered] = AccentDim;
        c[(int)ImGuiCol.SeparatorActive] = Accent;
        c[(int)ImGuiCol.Tab] = palette.child;
        c[(int)ImGuiCol.TabHovered] = new BFloat4(palette.frame.X + 0.030f, palette.frame.Y + 0.045f, palette.frame.Z + 0.065f, 1f);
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
        c[(int)ImGuiCol.TextSelectedBg] = new BFloat4(Accent.X, Accent.Y, Accent.Z, 0.35f);
        c[(int)ImGuiCol.NavCursor] = new BFloat4(Accent.X, Accent.Y, Accent.Z, 0.90f);
        c[(int)ImGuiCol.DragDropTarget] = new BFloat4(Accent.X, Accent.Y, Accent.Z, 0.65f);
        c[(int)ImGuiCol.TableRowBg] = new BFloat4(0f, 0f, 0f, 0f);
        c[(int)ImGuiCol.TableRowBgAlt] = new BFloat4(palette.frame.X, palette.frame.Y, palette.frame.Z, 0.35f);
    }
}
