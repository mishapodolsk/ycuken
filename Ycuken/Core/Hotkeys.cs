namespace Ycuken.Core;

/// <summary>Что делает горячая клавиша.</summary>
public enum HotkeyAction
{
    /// <summary>Исправить последнее набранное слово.</summary>
    FixLastWord = 0,

    /// <summary>Перевести выделенный текст.</summary>
    ConvertSelection = 1,

    /// <summary>Сменить регистр последнего слова.</summary>
    ToggleCase = 2,

    /// <summary>Транслитерировать последнее слово.</summary>
    Transliterate = 3,
}

/// <summary>
/// Одно назначение: действие и сочетание клавиш.
///
/// Сочетание хранится списком имён: модификаторы первыми, клавиша последней —
/// «Shift", "Pause». Такой файл настроек человек может прочитать и поправить руками,
/// а программа не зависит от кодов виртуальных клавиш между версиями Windows.
/// </summary>
public sealed class HotkeyBinding
{
    public HotkeyAction Action { get; set; }

    public List<string> Keys { get; set; } = new();

    public HotkeyBinding()
    {
    }

    public HotkeyBinding(HotkeyAction action, params string[] keys)
    {
        Action = action;
        Keys = keys.ToList();
    }

    /// <summary>Сочетание можно показать человеку: «Shift + Pause».</summary>
    public string Describe() => string.Join(" + ", Keys);

    public bool IsEmpty => Keys.Count == 0;

    public HotkeyBinding Clone() => new(Action, Keys.ToArray());

    /// <summary>Клавиша без модификаторов: Shift, Ctrl, Alt, Win — не годятся как основная.</summary>
    public string? MainKey => Keys.LastOrDefault(k => !Hotkeys.IsModifier(k));

    public bool Shift => Keys.Any(k => k == Hotkeys.Shift);

    public bool Ctrl => Keys.Any(k => k == Hotkeys.Ctrl);

    public bool Alt => Keys.Any(k => k == Hotkeys.Alt);

    public bool Win => Keys.Any(k => k == Hotkeys.Win);
}

/// <summary>
/// Таблица клавиш, которые можно назначать, и правила сочетаний.
///
/// Ограничения не случайны: одиночная буква или цифра в качестве горячей клавиши
/// отняла бы у человека обычный ввод, поэтому такие назначения отклоняются.
/// </summary>
public static class Hotkeys
{
    public const string Shift = "Shift";
    public const string Ctrl = "Ctrl";
    public const string Alt = "Alt";
    public const string Win = "Win";

    private static readonly Dictionary<string, uint> VirtualKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Pause"] = 0x13,
        ["ScrollLock"] = 0x91,
        ["Insert"] = 0x2D,
        ["Delete"] = 0x2E,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Left"] = 0x25,
        ["Up"] = 0x26,
        ["Right"] = 0x27,
        ["Down"] = 0x28,
        ["Space"] = 0x20,
        ["Tab"] = 0x09,
        ["Backspace"] = 0x08,
        ["Enter"] = 0x0D,
    };

    static Hotkeys()
    {
        for (var i = 0; i < 26; i++)
            VirtualKeys[((char)('A' + i)).ToString()] = (uint)(0x41 + i);

        for (var i = 0; i < 10; i++)
            VirtualKeys[((char)('0' + i)).ToString()] = (uint)(0x30 + i);

        for (var i = 1; i <= 12; i++)
            VirtualKeys["F" + i] = (uint)(0x6F + i);

        Names = VirtualKeys.Keys
            .Where(name => name.Length > 1 && name is not "Backspace")
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Клавиши, которые можно назначить (без модификаторов).</summary>
    public static IReadOnlyList<string> Names { get; }

    public static bool IsModifier(string name) =>
        name.Equals(Shift, StringComparison.OrdinalIgnoreCase)
        || name.Equals(Ctrl, StringComparison.OrdinalIgnoreCase)
        || name.Equals(Alt, StringComparison.OrdinalIgnoreCase)
        || name.Equals(Win, StringComparison.OrdinalIgnoreCase);

    public static bool TryGetVirtualKey(string name, out uint vk) =>
        VirtualKeys.TryGetValue(name, out vk);

    /// <summary>Имя клавиши по коду: нужно, когда сочетание ловит окно настроек.</summary>
    public static bool TryGetName(uint vk, out string name)
    {
        foreach (var pair in VirtualKeys)
        {
            if (pair.Value != vk) continue;

            name = pair.Key;
            return true;
        }

        name = string.Empty;
        return false;
    }

    /// <summary>Сочетание по умолчанию: как программа работала до настройки.</summary>
    public static List<HotkeyBinding> Defaults() => new()
    {
        new HotkeyBinding(HotkeyAction.FixLastWord, "Pause"),
        new HotkeyBinding(HotkeyAction.ConvertSelection, Shift, "Pause"),
        new HotkeyBinding(HotkeyAction.ToggleCase, Alt, "Pause"),
        new HotkeyBinding(HotkeyAction.Transliterate, Alt, "ScrollLock"),
    };

    public static string TitleOf(HotkeyAction action) => action switch
    {
        HotkeyAction.FixLastWord => "Исправить последнее слово",
        HotkeyAction.ConvertSelection => "Перевести выделенное",
        HotkeyAction.ToggleCase => "Сменить регистр последнего слова",
        HotkeyAction.Transliterate => "Транслитерировать слово",
        _ => action.ToString(),
    };

    public static string HintOf(HotkeyAction action) => action switch
    {
        HotkeyAction.FixLastWord => "Слово исправляется и печатается заново — например «руддщ» → «hello».",
        HotkeyAction.ConvertSelection => "Выделили текст и нажали — каждая буква меняет раскладку.",
        HotkeyAction.ToggleCase => "«привет» → «ПРИВЕТ» и обратно.",
        HotkeyAction.Transliterate => "«привет» → «privet».",
        _ => string.Empty,
    };

    /// <summary>
    /// Собрать сочетание из того, что нажал человек. Возвращает описание ошибки
    /// или null, если сочетание годится.
    /// </summary>
    public static string? Validate(bool shift, bool ctrl, bool alt, bool win, string keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName)) return "Клавиша не распознана.";
        if (!VirtualKeys.ContainsKey(keyName)) return $"Клавишу {keyName} назначать нельзя.";

        var hasModifier = shift || ctrl || alt || win;

        // Одиночную букву или цифру занимать нельзя: человек просто не сможет их печатать.
        var isLetterOrDigit = keyName.Length == 1 && char.IsLetterOrDigit(keyName[0]);
        if (!hasModifier && isLetterOrDigit)
            return "Без Ctrl, Alt или Shift буквы и цифры назначать нельзя — иначе их нельзя будет печатать.";

        if (!hasModifier && keyName is "Space" or "Tab" or "Enter" or "Backspace" or "Delete")
            return "Эта клавиша нужна для обычного ввода — добавьте Ctrl, Alt или Shift.";

        return null;
    }

    /// <summary>Собрать список имён для хранения: модификаторы сначала, клавиша в конце.</summary>
    public static List<string> Build(bool shift, bool ctrl, bool alt, bool win, string keyName)
    {
        var keys = new List<string>(4);
        if (ctrl) keys.Add(Ctrl);
        if (alt) keys.Add(Alt);
        if (shift) keys.Add(Shift);
        if (win) keys.Add(Win);
        keys.Add(keyName);
        return keys;
    }

    /// <summary>
    /// Совпадает ли сочетание с нажатием. Модификаторы сравниваются строго: назначили
    /// Alt+Pause — Shift+Alt+Pause срабатывать не должен, иначе одно нажатие делало бы
    /// два дела сразу.
    /// </summary>
    public static bool Matches(HotkeyBinding binding, uint vk, bool shift, bool alt, bool ctrl, bool win)
    {
        if (binding.IsEmpty) return false;

        var main = binding.MainKey;
        if (main is null) return false;
        if (!TryGetVirtualKey(main, out var mainVk) || mainVk != vk) return false;

        return binding.Shift == shift
               && binding.Ctrl == ctrl
               && binding.Alt == alt
               && binding.Win == win;
    }

    /// <summary>Проверка, что в списке нет двух действий на одном сочетании.</summary>
    public static string? FindConflict(IReadOnlyList<HotkeyBinding> bindings, HotkeyBinding changed)
    {
        var signature = Signature(changed);
        if (signature is null) return null;

        foreach (var other in bindings)
        {
            if (ReferenceEquals(other, changed) || other.Action == changed.Action) continue;
            if (Signature(other) == signature)
                return $"Это сочетание уже занято: {TitleOf(other.Action).ToLowerInvariant()}.";
        }

        return null;
    }

    private static string? Signature(HotkeyBinding binding)
    {
        if (binding.MainKey is null) return null;
        return $"{(binding.Ctrl ? 1 : 0)}{(binding.Alt ? 1 : 0)}{(binding.Shift ? 1 : 0)}{(binding.Win ? 1 : 0)}:{binding.MainKey.ToUpperInvariant()}";
    }

    /// <summary>
    /// Привести список из файла настроек к рабочему виду: неизвестные клавиши отбросить,
    /// недостающие действия заполнить умолчаниями. Настройки мог править человек руками.
    /// </summary>
    public static List<HotkeyBinding> Normalize(IReadOnlyList<HotkeyBinding>? source)
    {
        var result = new List<HotkeyBinding>();

        if (source is not null)
        {
            foreach (var binding in source)
            {
                if (binding is null) continue;
                if (!Enum.IsDefined(binding.Action)) continue;
                if (result.Any(b => b.Action == binding.Action)) continue;

                var keys = binding.Keys
                    .Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => k.Trim())
                    .Where(k => IsModifier(k) || VirtualKeys.ContainsKey(k))
                    .ToList();

                if (keys.Count == 0) continue;
                if (keys.All(IsModifier)) continue;

                // Модификаторы — в начало, клавиша — в конец: так описание читается.
                var main = keys.Last(k => !IsModifier(k));
                var modifiers = keys.Where(IsModifier)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var normalized = new HotkeyBinding
                {
                    Action = binding.Action,
                    Keys = modifiers.Concat(new[] { main }).ToList(),
                };

                if (Validate(normalized.Shift, normalized.Ctrl, normalized.Alt, normalized.Win, main) is not null)
                    continue;

                result.Add(normalized);
            }
        }

        foreach (var fallback in Defaults())
        {
            if (result.All(b => b.Action != fallback.Action))
                result.Add(fallback);
        }

        return result.OrderBy(b => b.Action).ToList();
    }
}
