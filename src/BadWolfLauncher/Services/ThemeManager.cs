using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using BadWolfLauncher.Core;

namespace BadWolfLauncher.Services;

// Bind brush colors to a shared palette. The explicit binding source keeps
// brushes live (and non-freezable), so existing controls and popup templates
// retain their brush references and update when the palette changes.
public static class ThemeManager
{
    public static ThemePalette Palette { get; } = new();

    internal static void Apply(LauncherTheme theme) => Palette.Apply(theme);
}

public sealed class ThemePalette : INotifyPropertyChanged
{
    private static readonly Dictionary<string, (Color Light, Color Dark)> Colors = new()
    {
        ["Surface"] = (Parse("#F1F4F9"), Parse("#111827")),
        ["Ink"] = (Parse("#17263D"), Parse("#ECF1FA")),
        ["Muted"] = (Parse("#53637C"), Parse("#A6B4C9")),
        ["Accent"] = (Parse("#3659C8"), Parse("#4C63C6")),
        ["AccentHover"] = (Parse("#2949B2"), Parse("#4058B8")),
        ["AccentPressed"] = (Parse("#213C96"), Parse("#3549A0")),
        ["InputSurface"] = (Parse("#FFFFFF"), Parse("#1C2739")),
        ["InputBorder"] = (Parse("#C7D1E0"), Parse("#52647F")),
        ["CardBorder"] = (Parse("#DCE3EF"), Parse("#354259")),
        ["HoverSurface"] = (Parse("#EDF2FD"), Parse("#26354D")),
        ["SelectedSurface"] = (Parse("#DFE8FF"), Parse("#31466E")),
        ["SelectedBorder"] = (Parse("#6482D8"), Parse("#829BF5")),
        ["TextSelectionSurface"] = (Parse("#83A6F0"), Parse("#5276C1")),
        ["DisabledSurface"] = (Parse("#E9EDF3"), Parse("#242E40")),
        ["GroupSurface"] = (Parse("#E6EDF7"), Parse("#25334A")),
        ["IconSurface"] = (Parse("#F1F4FA"), Parse("#2A384E")),
        ["DangerInk"] = (Parse("#A6293E"), Parse("#FF9BAB")),
        ["ScrollGrip"] = (Parse("#BAC7D9"), Parse("#64748B")),
        ["ScrollHover"] = (Parse("#8C9FB9"), Parse("#879AB5")),
        ["FolderInk"] = (Parse("#C28C35"), Parse("#E6B75E")),
        ["AccentInk"] = (Parse("#3659C8"), Parse("#A9BAFF")),
    };

    private LauncherTheme _theme = LauncherTheme.Light;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Color this[string key] => _theme == LauncherTheme.Dark ? Colors[key].Dark : Colors[key].Light;

    internal void Apply(LauncherTheme theme)
    {
        if (_theme == theme) return;
        _theme = theme;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
    }

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value)!;
}
