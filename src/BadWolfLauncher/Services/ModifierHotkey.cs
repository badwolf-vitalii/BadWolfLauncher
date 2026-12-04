using System.Collections.Generic;

namespace BadWolfLauncher.Services;

// Pure release-only modifier chord recognizer; fed by WindowsKeyHook.
internal sealed class ModifierChord
{
    private readonly HashSet<int> _modifiers = new();
    private readonly HashSet<int> _otherKeys = new();
    private bool _candidate, _cancelled;

    private static bool IsModifier(int key) => key is 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    private bool AllPressed =>
        (_modifiers.Contains(0xA2) || _modifiers.Contains(0xA3)) &&
        (_modifiers.Contains(0xA4) || _modifiers.Contains(0xA5)) &&
        (_modifiers.Contains(0x5B) || _modifiers.Contains(0x5C));

    public void Reset(IEnumerable<int> pressed)
    {
        _modifiers.Clear();
        _otherKeys.Clear();
        foreach (var key in pressed)
        {
            if (IsModifier(key)) _modifiers.Add(key);
            else _otherKeys.Add(key);
        }
        _candidate = false;
        _cancelled = _modifiers.Count != 0;
    }

    public void Cancel() => _cancelled = _modifiers.Count != 0;

    // Activate only after every chord modifier has been released. Any other
    // key held or used during the entire gesture cancels it, even if that
    // key is released before Ctrl, Alt or Win.
    public bool Update(int key, bool pressed)
    {
        if (!IsModifier(key))
        {
            if (pressed) _otherKeys.Add(key);
            else _otherKeys.Remove(key);
            if (_modifiers.Count != 0) _cancelled = true;
            return false;
        }

        if (pressed)
        {
            if (_modifiers.Count == 0)
            {
                _candidate = false;
                _cancelled = _otherKeys.Count != 0;
            }
            _modifiers.Add(key);
            if (AllPressed && !_cancelled) _candidate = true;
            return false;
        }

        if (!_modifiers.Remove(key) || _modifiers.Count != 0) return false;
        var activate = _candidate && !_cancelled;
        _candidate = false;
        _cancelled = false;
        return activate;
    }
}
