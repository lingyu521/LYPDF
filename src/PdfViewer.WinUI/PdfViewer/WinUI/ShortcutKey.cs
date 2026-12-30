// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace PdfViewer.WinUI;

// Win32 virtual-key numbers and WinUI modifiers. Stored as portable readable
// strings. No localized menu caption or control index is used as a key.
internal readonly record struct ShortcutKey(int Key, int Modifiers)
{
    internal const int Ctrl = 1, Alt = 2, Shift = 4;

    private string Name => Key switch
    {
        >= 65 and <= 90 or >= 48 and <= 57 => ((char)Key).ToString(),
        >= 112 and <= 123 => "F" + (Key - 111),
        33 => "PgUp", 34 => "PgDn", 35 => "End", 36 => "Home", 45 => "Insert",
        9 => "Tab", 187 => "+", 189 => "-", 188 => ",", 190 => ".",
        191 => "/", 219 => "[", 221 => "]", 220 => "\\", 186 => ";",
        _ => ""
    };

    public override string ToString() => ((Modifiers & Ctrl) != 0 ? "Ctrl+" : "") +
        ((Modifiers & Alt) != 0 ? "Alt+" : "") +
        ((Modifiers & Shift) != 0 ? "Shift+" : "") + Name;

    internal bool Allowed => Modifiers is >= 0 and < 8 && Name.Length > 0 &&
        (Key is not (33 or 34 or 35 or 36 or 45) || Modifiers == 0) &&
        (Key != 9 || Modifiers == Ctrl || Modifiers == (Ctrl | Shift)) &&
        (Key is not (118 or 119 or 120) || (Modifiers & (Ctrl | Alt)) != 0) &&
        (Modifiers != Alt || Key is >= 49 and <= 57) &&
        (Modifiers != (Alt | Shift)) &&
        (Modifiers != Ctrl || Key is not (67 or 86 or 88 or 219 or 221)) &&
        (Modifiers != (Ctrl | Shift) || Key is not (86 or 219 or 221)) &&
        (Key is not (187 or 189) || (Modifiers & (Ctrl | Alt)) != 0);

    internal static bool TryParse(string? text, out ShortcutKey value)
    {
        value = default;
        if (string.IsNullOrEmpty(text)) return false;
        int mods = 0;
        string tail = text;
        foreach (var (prefix, flag) in new[] { ("Ctrl+", Ctrl), ("Alt+", Alt), ("Shift+", Shift) })
            if (tail.StartsWith(prefix, StringComparison.Ordinal))
            {
                mods |= flag;
                tail = tail[prefix.Length..];
            }
        int key = tail switch
        {
            "PgUp" => 33, "PgDn" => 34, "End" => 35, "Home" => 36, "Insert" => 45,
            "Tab" => 9, "+" => 187, "-" => 189, "," => 188, "." => 190,
            "/" => 191, "[" => 219, "]" => 221, "\\" => 220, ";" => 186,
            { Length: 1 } when tail[0] is >= 'A' and <= 'Z' or >= '0' and <= '9' => tail[0],
            _ when tail.StartsWith('F') && int.TryParse(tail.AsSpan(1), out int n) && n is >= 1 and <= 12 => 111 + n,
            _ => 0
        };
        value = new ShortcutKey(key, mods);
        return value.Allowed && value.ToString() == text;
    }

    internal static Dictionary<string, string> Resolve(IReadOnlyDictionary<string, string> defaults,
        IReadOnlyDictionary<string, string>? overrides)
    {
        var result = new Dictionary<string, string>(defaults);
        if (overrides == null) return result;
        foreach (var (id, value) in overrides)
            if (result.ContainsKey(id) && (value == "" || TryParse(value, out _)))
                result[id] = value;
        // An existing user binding predates the quick-find default. Keep that
        // binding and leave the new menu command available without a gesture.
        if (!overrides.ContainsKey("QuickFind") && defaults.TryGetValue("QuickFind", out string? find) &&
            find.Length != 0 && result.Any(p => p.Key != "QuickFind" && p.Value == find))
            result["QuickFind"] = "";
        if (!overrides.ContainsKey("MenuPdfSearch") && defaults.TryGetValue("MenuPdfSearch", out var search) &&
            search.Length != 0 && result.Any(p => p.Key != "MenuPdfSearch" && p.Value == search))
            result["MenuPdfSearch"] = "";
        // Conflicting or partially corrupt preferences must never dispatch a
        // different command. Revert the affected group including swap chains.
        while (true)
        {
            var conflicts = result.Where(p => p.Value.Length != 0).GroupBy(p => p.Value)
                .Where(g => g.Count() > 1).SelectMany(g => g).Where(p => p.Value != defaults[p.Key]).ToArray();
            if (conflicts.Length == 0) break;
            foreach (var p in conflicts) result[p.Key] = defaults[p.Key];
        }
        return result;
    }
}
