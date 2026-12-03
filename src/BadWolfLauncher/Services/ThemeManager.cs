using System;
using System.Windows;
using System.Windows.Media;
using BadWolfLauncher.Core;

namespace BadWolfLauncher.Services;

// Replace the palette resources rather than mutating shared/frozen brushes.
// All palette consumers use DynamicResource, including template states.
internal static class ThemeManager
{
    internal static void Apply(LauncherTheme theme)
    {
        var resources = System.Windows.Application.Current.Resources;
        var dark = theme == LauncherTheme.Dark;
        Set("Surface", dark ? "#111827" : "#F1F4F9");
        Set("Ink", dark ? "#ECF1FA" : "#17263D");
        Set("Muted", dark ? "#A6B4C9" : "#53637C");
        Set("Accent", dark ? "#4C63C6" : "#3659C8");
        Set("AccentHover", dark ? "#4058B8" : "#2949B2");
        Set("AccentPressed", dark ? "#3549A0" : "#213C96");
        Set("InputSurface", dark ? "#1C2739" : "#FFFFFF");
        Set("InputBorder", dark ? "#52647F" : "#C7D1E0");
        Set("CardBorder", dark ? "#354259" : "#DCE3EF");
        Set("HoverSurface", dark ? "#26354D" : "#EDF2FD");
        Set("SelectedSurface", dark ? "#31466E" : "#DFE8FF");
        Set("SelectedBorder", dark ? "#829BF5" : "#6482D8");
        Set("TextSelectionSurface", dark ? "#5276C1" : "#83A6F0");
        Set("DisabledSurface", dark ? "#242E40" : "#E9EDF3");
        Set("GroupSurface", dark ? "#25334A" : "#E6EDF7");
        Set("IconSurface", dark ? "#2A384E" : "#F1F4FA");
        Set("DangerInk", dark ? "#FF9BAB" : "#A6293E");
        Set("ScrollGrip", dark ? "#64748B" : "#BAC7D9");
        Set("ScrollHover", dark ? "#879AB5" : "#8C9FB9");
        Set("FolderInk", dark ? "#E6B75E" : "#C28C35");
        Set("AccentInk", dark ? "#A9BAFF" : "#3659C8");

        void Set(string key, string value)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)!);
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
