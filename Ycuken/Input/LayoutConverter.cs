using System.Text;

namespace Ycuken.Input;

/// <summary>
/// Конвертация символов между физическими раскладками US QWERTY и RU ЙЦУКЕН.
/// Сохраняет регистр и корректно обрабатывает Shift-символы.
/// </summary>
public static class LayoutConverter
{
    // Английский символ -> русский символ (та же физическая клавиша).
    private static readonly Dictionary<char, char> EnToRu = new()
    {
        // буквы
        ['q'] = 'й', ['w'] = 'ц', ['e'] = 'у', ['r'] = 'к', ['t'] = 'е', ['y'] = 'н', ['u'] = 'г',
        ['i'] = 'ш', ['o'] = 'щ', ['p'] = 'з', ['['] = 'х', [']'] = 'ъ',
        ['a'] = 'ф', ['s'] = 'ы', ['d'] = 'в', ['f'] = 'а', ['g'] = 'п', ['h'] = 'р', ['j'] = 'о',
        ['k'] = 'л', ['l'] = 'д', [';'] = 'ж', ['\''] = 'э',
        ['z'] = 'я', ['x'] = 'ч', ['c'] = 'с', ['v'] = 'м', ['b'] = 'и', ['n'] = 'т', ['m'] = 'ь',
        [','] = 'б', ['.'] = 'ю', ['/'] = '.',
        // верхний регистр и Shift-символы
        ['`'] = 'ё', ['~'] = 'Ё',
        ['@'] = '"', ['#'] = '№', ['$'] = ';', ['^'] = ':', ['&'] = '?',
        ['{'] = 'Х', ['}'] = 'Ъ',
        [':'] = 'Ж', ['"'] = 'Э',
        ['<'] = 'Б', ['>'] = 'Ю',
        ['?'] = ',', ['|'] = '/',
    };

    // Русский символ -> английский символ (та же физическая клавиша).
    private static readonly Dictionary<char, char> RuToEn = new()
    {
        ['й'] = 'q', ['ц'] = 'w', ['у'] = 'e', ['к'] = 'r', ['е'] = 't', ['н'] = 'y', ['г'] = 'u',
        ['ш'] = 'i', ['щ'] = 'o', ['з'] = 'p', ['х'] = '[', ['ъ'] = ']',
        ['ф'] = 'a', ['ы'] = 's', ['в'] = 'd', ['а'] = 'f', ['п'] = 'g', ['р'] = 'h', ['о'] = 'j',
        ['л'] = 'k', ['д'] = 'l', ['ж'] = ';', ['э'] = '\'',
        ['я'] = 'z', ['ч'] = 'x', ['с'] = 'c', ['м'] = 'v', ['и'] = 'b', ['т'] = 'n', ['ь'] = 'm',
        ['б'] = ',', ['ю'] = '.', ['.'] = '/',
        // Shift-символы (заданы явно, чтобы регистр не ломал спецсимволы)
        ['ё'] = '`', ['Ё'] = '~',
        ['Х'] = '{', ['Ъ'] = '}',
        ['Ж'] = ':', ['Э'] = '"',
        ['Б'] = '<', ['Ю'] = '>',
        ['№'] = '#', ['"'] = '@', [';'] = '$', [':'] = '^', ['?'] = '&',
        [','] = '?', ['/'] = '|',
    };

    // Транслитерация RU -> Latin (для Alt+ScrollLock).
    private static readonly Dictionary<char, string> Translit = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ё'] = "yo",
        ['ж'] = "zh", ['з'] = "z", ['и'] = "i", ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m",
        ['н'] = "n", ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u",
        ['ф'] = "f", ['х'] = "kh", ['ц'] = "ts", ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sch",
        ['ъ'] = "", ['ы'] = "y", ['ь'] = "", ['э'] = "e", ['ю'] = "yu", ['я'] = "ya",
    };

    public static string ToRussian(string latin) => ConvertByMap(latin, EnToRu);

    public static string ToEnglish(string cyrillic) => ConvertByMap(cyrillic, RuToEn);

    public static bool HasLatin(string s) => s.Any(IsLatinLetter);

    public static bool HasCyrillic(string s) => s.Any(IsCyrillicLetter);

    public static string Transliterate(string text)
    {
        var sb = new StringBuilder(text.Length * 2);
        foreach (var ch in text)
        {
            var lower = char.ToLowerInvariant(ch);
            if (Translit.TryGetValue(lower, out var latin))
            {
                sb.Append(char.IsUpper(ch) && latin.Length > 0
                    ? char.ToUpperInvariant(latin[0]) + latin[1..]
                    : latin);
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    private static string ConvertByMap(string text, Dictionary<char, char> map)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (map.TryGetValue(ch, out var mapped))
            {
                sb.Append(mapped);
                continue;
            }

            var lower = char.ToLowerInvariant(ch);
            if (lower != ch && map.TryGetValue(lower, out var lowerMapped))
            {
                sb.Append(char.ToUpperInvariant(lowerMapped));
            }
            else
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    public static bool IsLatinLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    public static bool IsCyrillicLetter(char c) => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё';

    public static bool IsLetter(char c) => IsLatinLetter(c) || IsCyrillicLetter(c);

    /// <summary>
    /// Знак, который на другой раскладке — буква: запятая ↔ б, точка ↔ ю, «;» ↔ ж, «[» ↔ х.
    /// Такой знак ещё не значит «слово кончилось»: в «rj,ehf» запятая — это буква «б».
    /// </summary>
    public static bool IsTokenPunctuation(char c) =>
        !IsLetter(c) && (EnToRu.ContainsKey(c) || RuToEn.ContainsKey(c));

    /// <summary>Часть слова: буква или знак, который на другой раскладке был бы буквой.</summary>
    public static bool IsTokenChar(char c) => IsLetter(c) || IsTokenPunctuation(c);

    /// <summary>Строка целиком из латиницы? (пробелы/цифры допускаются)</summary>
    public static bool IsLatinWord(string s) => s.Length > 0 && s.All(IsLatinLetter);

    public static bool IsCyrillicWord(string s) => s.Length > 0 && s.All(IsCyrillicLetter);

    /// <summary>
    /// Слово в одной раскладке, где знаки допустимы внутри: «rj,ehf», «ghbdtn,».
    /// Хотя бы одна буква нужна — иначе переводить нечего.
    /// </summary>
    public static bool IsLatinToken(string s)
    {
        var hasLetter = false;

        foreach (var c in s)
        {
            if (IsLatinLetter(c)) hasLetter = true;
            else if (!IsTokenPunctuation(c)) return false;
        }

        return hasLetter;
    }

    public static bool IsCyrillicToken(string s)
    {
        var hasLetter = false;

        foreach (var c in s)
        {
            if (IsCyrillicLetter(c)) hasLetter = true;
            else if (!IsTokenPunctuation(c)) return false;
        }

        return hasLetter;
    }

    /// <summary>
    /// Отделить хвостовые знаки от слова: «ghbdtn,» — это слово «ghbdtn» и пунктуация «,».
    /// Хвост переводить нельзя: иначе «ghbdtn,» превратилось бы в «приветб» — запятая
    /// в конце фразы остаётся запятой, а не буквой «б».
    /// </summary>
    public static void SplitTrailingPunctuation(string token, out string core, out string suffix)
    {
        var end = token.Length;
        while (end > 0 && IsTokenPunctuation(token[end - 1]))
            end--;

        core = token[..end];
        suffix = token[end..];
    }

    /// <summary>
    /// Поменять раскладку каждой буквы: латиница → кириллица, кириллица → латиница.
    /// Нужно для Shift+Pause на смешанном выделении, где переводить в одну сторону
    /// нельзя: половина строки уже в нужной раскладке. Знаки остаются знаками —
    /// в смешанном тексте нельзя угадать, запятая это или буква «б».
    /// </summary>
    public static string Flip(string text)
    {
        var sb = new StringBuilder(text.Length);

        foreach (var ch in text)
        {
            if (IsCyrillicLetter(ch)) sb.Append(ConvertChar(ch, RuToEn));
            else if (IsLatinLetter(ch)) sb.Append(ConvertChar(ch, EnToRu));
            else sb.Append(ch);
        }

        return sb.ToString();
    }

    private static char ConvertChar(char ch, Dictionary<char, char> map)
    {
        if (map.TryGetValue(ch, out var mapped)) return mapped;

        var lower = char.ToLowerInvariant(ch);
        if (lower != ch && map.TryGetValue(lower, out var lowerMapped))
            return char.ToUpperInvariant(lowerMapped);

        return ch;
    }
}
