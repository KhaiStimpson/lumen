using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.App.Diff;
using Lumen.App.Services;

namespace Lumen.App.ViewModels;

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

public enum MotionChoice
{
    System,
    Reduced,
    Full,
}

/// <summary>App-only preferences (app.json, never the engine's settings.json). Each applies at once.</summary>
public sealed partial class AppearanceViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly string _settingsPath;

    public AppearanceViewModel(AppSettings settings, string settingsPath)
    {
        _settings = settings;
        _settingsPath = settingsPath;
        Theme = settings.Theme switch
        {
            "Light" => ThemeChoice.Light,
            "Dark" => ThemeChoice.Dark,
            _ => ThemeChoice.System,
        };
        Motion = settings.ReducedMotion switch
        {
            true => MotionChoice.Reduced,
            false => MotionChoice.Full,
            null => MotionChoice.System,
        };
        TestsInOneSlice = settings.TestsInOneSlice;

        // Code zoom and tab width are app-wide (every editor follows CodeAreaSettings); this view model saves them.
        CodeAreaSettings code = Diff.CodeAreaSettings.Current;
        code.Zoom = Math.Clamp(settings.CodeZoom, Diff.CodeAreaSettings.MinZoom, Diff.CodeAreaSettings.MaxZoom);
        code.TabSize = settings.TabSize is >= 1 and <= 16 ? settings.TabSize : Diff.CodeAreaSettings.DefaultTabSize;
        code.MemberLenses = settings.MemberLenses;
        code.Apply();
        code.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Diff.CodeAreaSettings.Zoom) && _settings.CodeZoom != code.Zoom)
            {
                _settings.CodeZoom = code.Zoom;
                _settings.Save(_settingsPath);
                OnPropertyChanged(nameof(CodeZoom));
            }
            else if (e.PropertyName == nameof(Diff.CodeAreaSettings.MemberLenses) && _settings.MemberLenses != code.MemberLenses)
            {
                _settings.MemberLenses = code.MemberLenses;
                _settings.Save(_settingsPath);
                OnPropertyChanged(nameof(MemberLenses));
            }
            else if (e.PropertyName == nameof(Diff.CodeAreaSettings.TabSize) && _settings.TabSize != code.TabSize)
            {
                _settings.TabSize = code.TabSize;
                _settings.Save(_settingsPath);
                OnPropertyChanged(nameof(TabSize));
            }
        };
    }

    /// <summary>Code zoom in percent; the same value Ctrl+wheel and Ctrl+plus / minus / 0 change.</summary>
    public int CodeZoom
    {
        get => Diff.CodeAreaSettings.Current.Zoom;
        set
        {
            if (value != Diff.CodeAreaSettings.Current.Zoom)
            {
                Diff.CodeAreaSettings.Current.Zoom = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Columns per tab stop.</summary>
    public int TabSize
    {
        get => Diff.CodeAreaSettings.Current.TabSize;
        set
        {
            if (value != Diff.CodeAreaSettings.Current.TabSize)
            {
                Diff.CodeAreaSettings.Current.TabSize = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Lenses above changed types and members ("3 references, 1 outside this change").</summary>
    public bool MemberLenses
    {
        get => Diff.CodeAreaSettings.Current.MemberLenses;
        set
        {
            if (value != Diff.CodeAreaSettings.Current.MemberLenses)
            {
                Diff.CodeAreaSettings.Current.MemberLenses = value;
                OnPropertyChanged();
            }
        }
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void SetMemberLenses(string on) => MemberLenses = bool.Parse(on);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    public void ResetZoom() => CodeZoom = 100;

    /// <summary>Where changed tests go in the slice list: with the code they test (false) or in one Tests slice (true).</summary>
    [ObservableProperty]
    public partial bool TestsInOneSlice { get; set; }

    partial void OnTestsInOneSliceChanged(bool value)
    {
        _settings.TestsInOneSlice = value;
        _settings.Save(_settingsPath);
    }

    [ObservableProperty]
    public partial ThemeChoice Theme { get; set; }

    [ObservableProperty]
    public partial MotionChoice Motion { get; set; }

    partial void OnThemeChanged(ThemeChoice value)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = value switch
            {
                ThemeChoice.Light => ThemeVariant.Light,
                ThemeChoice.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }

        _settings.Theme = value.ToString();
        _settings.Save(_settingsPath);
    }

    partial void OnMotionChanged(MotionChoice value)
    {
        _settings.ReducedMotion = value switch
        {
            MotionChoice.Reduced => true,
            MotionChoice.Full => false,
            _ => null,
        };
        App.ReducedMotionPreference = _settings.ReducedMotion;
        _settings.Save(_settingsPath);
    }
}
