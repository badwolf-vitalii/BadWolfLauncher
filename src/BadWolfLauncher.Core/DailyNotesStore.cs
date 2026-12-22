using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BadWolfLauncher.Core;

public sealed record DailyNote(string Text, string Duration)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(Text) && string.IsNullOrWhiteSpace(Duration);
}

public static class JiraNoteDuration
{
    // Jira-style units; keep the original text rather than converting using
    // potentially different Jira workday/workweek settings.
    public static bool IsValid(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        return Regex.IsMatch(value.Trim(),
            @"\A(?=[0-9])(?:[0-9]+w\s*)?(?:[0-9]+d\s*)?(?:[0-9]+h\s*)?(?:[0-9]+m)?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

public sealed class DailyNotesStore(string path)
{
    private readonly string _path = Path.GetFullPath(path);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public Dictionary<DateOnly, List<DailyNote>> Load()
    {
        if (!File.Exists(_path)) return new();
        var data = JsonSerializer.Deserialize<Dictionary<DateOnly, List<DailyNote>>>(File.ReadAllText(_path), Options)
            ?? throw new InvalidDataException("Invalid daily notes file.");
        if (data.Values.Any(notes => notes is null || notes.Any(n => n is null || n.Text is null || n.Duration is null)))
            throw new InvalidDataException("Invalid daily notes file.");
        return data.Where(pair => pair.Value.Any(n => !n.IsEmpty))
            .ToDictionary(pair => pair.Key, pair => pair.Value.Where(n => !n.IsEmpty).ToList());
    }

    public void Save(IReadOnlyDictionary<DateOnly, List<DailyNote>> data)
    {
        var nonEmpty = data.Select(pair => (pair.Key, Notes: pair.Value.Where(n => !n.IsEmpty).ToList()))
            .Where(pair => pair.Notes.Count > 0).ToDictionary(pair => pair.Key, pair => pair.Notes);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(nonEmpty, Options));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
