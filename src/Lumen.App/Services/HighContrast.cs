using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace Lumen.App.Services;

/// <summary>
/// Windows contrast themes (Sagaro standard section 13): while one is on, the Gauge roles take the system's colours,
/// so selection, the current nav item, the palette's active option, pressed segments and focus use Highlight /
/// HighlightText, control borders use ButtonText, and text and surfaces use WindowText and Window. The colours are
/// the user's, read at run time, so they can't be generated with the other themes.
/// </summary>
public static partial class HighContrast
{
    private static ResourceDictionary? _applied;

    /// <summary>The system colours a contrast theme supplies.</summary>
    public sealed record SystemColors(Color Window, Color WindowText, Color Highlight, Color HighlightText, Color ButtonText, Color GrayText);

    /// <summary>Applies the contrast colours now and whenever the preference or the system colours change.</summary>
    public static void Attach(Application app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.PlatformSettings is not { } settings)
        {
            return;
        }

        Apply(app, settings.GetColorValues());
        settings.ColorValuesChanged += (_, values) => Apply(app, values);
    }

    private static void Apply(Application app, PlatformColorValues values)
    {
        if (_applied is not null)
        {
            app.Resources.MergedDictionaries.Remove(_applied);
            _applied = null;
        }

        if (values.ContrastPreference != ColorContrastPreference.High || ReadSystemColors() is not { } colors)
        {
            return;
        }

        _applied = Build(colors);
        app.Resources.MergedDictionaries.Add(_applied);
    }

    /// <summary>The Gauge roles in a contrast theme: each one a system colour, as Color and brush keys.</summary>
    public static ResourceDictionary Build(SystemColors colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        Dictionary<string, Color> roles = new(StringComparer.Ordinal)
        {
            ["Bg0"] = colors.Window,
            ["Bg1"] = colors.Window,
            ["Bg2"] = colors.Window,
            ["Bg3"] = colors.Window,
            ["Bg4"] = colors.Highlight,
            ["Fg0"] = colors.WindowText,
            ["Fg1"] = colors.WindowText,
            ["Fg2"] = colors.WindowText,
            ["Fg3"] = colors.GrayText,
            ["Line"] = colors.WindowText,
            ["Line2"] = colors.ButtonText,
            ["LineCtl"] = colors.ButtonText,
            ["Accent"] = colors.Highlight,
            ["AccentInk"] = colors.HighlightText,
            ["AccentHover"] = colors.Highlight,
            ["Sel"] = colors.Highlight,
            ["SelFg"] = colors.HighlightText,
            ["SelCrit"] = colors.HighlightText,
            ["SelWarn"] = colors.HighlightText,
            ["SelEdge"] = colors.HighlightText,
            ["SynText"] = colors.WindowText,
        };

        ResourceDictionary dictionary = [];
        foreach ((string role, Color color) in roles)
        {
            dictionary[$"Gauge.{role}.Color"] = color;
            dictionary[$"Gauge.{role}"] = new SolidColorBrush(color);
        }

        return dictionary;
    }

    private static SystemColors? ReadSystemColors()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return new SystemColors(
                FromWin32(GetSysColor(ColorWindow)),
                FromWin32(GetSysColor(ColorWindowText)),
                FromWin32(GetSysColor(ColorHighlight)),
                FromWin32(GetSysColor(ColorHighlightText)),
                FromWin32(GetSysColor(ColorButtonText)),
                FromWin32(GetSysColor(ColorGrayText)));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    // GetSysColor returns 0x00BBGGRR.
    private static Color FromWin32(uint bgr) => Color.FromRgb((byte)(bgr & 0xFF), (byte)((bgr >> 8) & 0xFF), (byte)((bgr >> 16) & 0xFF));

    private const int ColorWindow = 5;
    private const int ColorWindowText = 8;
    private const int ColorHighlight = 13;
    private const int ColorHighlightText = 14;
    private const int ColorGrayText = 17;
    private const int ColorButtonText = 18;

    [LibraryImport("user32.dll")]
    private static partial uint GetSysColor(int index);
}
