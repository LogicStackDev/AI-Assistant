using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SystemControlPanel.Application.Input;

/// <summary>Разобранное глобальное сочетание клавиш Windows (модификаторы + виртуальный код клавиши).</summary>
public sealed record HotkeyGesture(uint Modifiers, uint VirtualKey)
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    private static readonly Dictionary<string, uint> ModifierAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = ModControl,
        ["control"] = ModControl,
        ["ctl"] = ModControl,
        ["alt"] = ModAlt,
        ["shift"] = ModShift,
        ["win"] = ModWin,
        ["windows"] = ModWin,
    };

    private static readonly Dictionary<string, (uint Code, string Display)> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = (0x20, "Space"),
        ["tab"] = (0x09, "Tab"),
        ["enter"] = (0x0D, "Enter"),
        ["insert"] = (0x2D, "Insert"),
        ["delete"] = (0x2E, "Delete"),
        ["home"] = (0x24, "Home"),
        ["end"] = (0x23, "End"),
        ["pageup"] = (0x21, "PageUp"),
        ["pagedown"] = (0x22, "PageDown"),
        ["printscreen"] = (0x2C, "PrintScreen"),
        ["up"] = (0x26, "Up"),
        ["down"] = (0x28, "Down"),
        ["left"] = (0x25, "Left"),
        ["right"] = (0x27, "Right"),
    };

    /// <summary>Строковое представление в каноническом порядке модификаторов: Ctrl+Alt+Shift+Win+Key.</summary>
    public string ToDisplayString()
    {
        var parts = new List<string>();
        if ((Modifiers & ModControl) != 0)
        {
            parts.Add("Ctrl");
        }

        if ((Modifiers & ModAlt) != 0)
        {
            parts.Add("Alt");
        }

        if ((Modifiers & ModShift) != 0)
        {
            parts.Add("Shift");
        }

        if ((Modifiers & ModWin) != 0)
        {
            parts.Add("Win");
        }

        parts.Add(KeyDisplayName(VirtualKey));
        return string.Join("+", parts);
    }

    /// <summary>Разбирает строку вида «Ctrl+Alt+1». Требуется хотя бы один модификатор и ровно одна клавиша.</summary>
    public static bool TryParse(string? text, out HotkeyGesture? gesture, out string error)
    {
        gesture = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Сочетание клавиш не задано.";
            return false;
        }

        var tokens = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            error = "Сочетание клавиш не задано.";
            return false;
        }

        uint modifiers = 0;
        string? keyToken = null;
        foreach (var token in tokens)
        {
            if (ModifierAliases.TryGetValue(token, out var modifier))
            {
                modifiers |= modifier;
            }
            else if (keyToken is null)
            {
                keyToken = token;
            }
            else
            {
                error = "Укажите ровно одну основную клавишу, например Ctrl+Alt+1.";
                return false;
            }
        }

        if (modifiers == 0)
        {
            error = "Нужен хотя бы один модификатор: Ctrl, Alt, Shift или Win.";
            return false;
        }

        if (keyToken is null || !TryParseKey(keyToken, out var virtualKey))
        {
            error = $"Не удалось распознать клавишу «{keyToken ?? "?"}». Допустимы 0–9, A–Z, F1–F24 и основные служебные клавиши.";
            return false;
        }

        gesture = new HotkeyGesture(modifiers, virtualKey);
        return true;
    }

    private static bool TryParseKey(string token, out uint virtualKey)
    {
        virtualKey = 0;
        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is >= '0' and <= '9')
            {
                virtualKey = (uint)ch;
                return true;
            }

            if (ch is >= 'A' and <= 'Z')
            {
                virtualKey = (uint)ch;
                return true;
            }

            return false;
        }

        if (token.Length is >= 2 and <= 3 && (token[0] is 'F' or 'f') &&
            int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var fn) &&
            fn is >= 1 and <= 24)
        {
            virtualKey = (uint)(0x70 + fn - 1);
            return true;
        }

        if (NamedKeys.TryGetValue(token, out var named))
        {
            virtualKey = named.Code;
            return true;
        }

        return false;
    }

    private static string KeyDisplayName(uint virtualKey)
    {
        if (virtualKey is >= 0x30 and <= 0x39)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x41 and <= 0x5A)
        {
            return ((char)virtualKey).ToString();
        }

        if (virtualKey is >= 0x70 and <= 0x87)
        {
            return "F" + (virtualKey - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
        }

        return NamedKeys.Values.FirstOrDefault(k => k.Code == virtualKey).Display ?? ("0x" + virtualKey.ToString("X2", CultureInfo.InvariantCulture));
    }
}
