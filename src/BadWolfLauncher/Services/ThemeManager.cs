using System;
using System.Linq;
using System.Windows;
using BadWolfLauncher.Core;

namespace BadWolfLauncher.Services;

// Keep styles stable and swap the complete palette dictionary in one step.
// Window-level dictionaries also invalidate resources for already-open controls.
internal static class ThemeManager
{
    internal static void Apply(LauncherTheme theme)
    {
        var application = System.Windows.Application.Current;
        ReplacePalette(application.Resources, theme);
        foreach (Window window in application.Windows.Cast<Window>().ToArray())
            ReplacePalette(window.Resources, theme);
    }

    private static void ReplacePalette(ResourceDictionary resources, LauncherTheme theme)
    {
        var dictionaries = resources.MergedDictionaries;
        var source = new Uri($"pack://application:,,,/BadWolfLauncher;component/Themes/{theme}.xaml", UriKind.Absolute);
        var next = new ResourceDictionary { Source = source };
        for (var index = dictionaries.Count - 1; index >= 0; index--)
        {
            var name = dictionaries[index].Source?.OriginalString.Replace('\\', '/');
            if (name is null ||
                (!name.EndsWith("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase) &&
                 !name.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase))) continue;
            dictionaries[index] = next;
            return;
        }
        dictionaries.Add(next);
    }
}
