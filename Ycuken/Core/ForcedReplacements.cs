using Ycuken.Input;

namespace Ycuken.Core;

/// <summary>Пара «что набирают → что должно получиться».</summary>
public readonly record struct ForcedPair(string Typed, string Target);

public enum ForcedAddStatus
{    /// <summary>Добавлено.</summary>
    Added,

    /// <summary>Такая левая часть уже есть.</summary>
    Duplicate,

    /// <summary>Левая часть не буквы: слово набирается до разделителя, знаки в него не попадут.</summary>
    NotTypedWord,

    /// <summary>Правая часть не буквы: программа умеет печатать только слова.</summary>
    NotTargetWord,

    /// <summary>Обе части совпадают — заменять нечего.</summary>
    SameWord,
}

/// <summary>
/// Итог добавления замены: принято ли и не пришлось ли убрать слово из исключений
/// (одно и то же слово не может быть в обоих списках).
/// </summary>
public readonly record struct ForcedAddOutcome(ForcedAddStatus Status, bool RemovedFromExceptions)
{
    public bool Added => Status == ForcedAddStatus.Added;
}

/// <summary>
/// «Принудительные» замены: слова, которые переключаются всегда, не спрашивая подсказку.
///
/// Обычный путь (см. <see cref="SwitcherEngine"/>) — эвристика: она сравнивает «английскость»
/// набранного и «русскость» его перевода и на коротких словах честно молчит. Здесь другое
/// правило: раз человек сказал, что «z» — это «я», значит так и печатаем.
///
/// Хранится именно та форма, которую набирают, — в списке исключений так же, поэтому
/// слово не может быть в обоих списках одновременно (следит движок).
/// </summary>
public sealed class ForcedReplacements
{
    private const int MaxWordLength = 64;

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _pairs = new(StringComparer.OrdinalIgnoreCase);

    public int Count
    {
        get
        {
            lock (_gate) return _pairs.Count;
        }
    }

    /// <summary>Пары в порядке левой части — так их видно в окне.</summary>
    public IReadOnlyList<ForcedPair> Pairs
    {
        get
        {
            lock (_gate)
            {
                return _pairs
                    .OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase)
                    .Select(pair => new ForcedPair(pair.Key, pair.Value))
                    .ToList();
            }
        }
    }

    /// <summary>
    /// Есть ли готовая замена для набранного. Регистр набранного переносится на результат:
    /// «Z» при паре «z → я» даст «Я», а «ZGHBDTN» — «ПРИВЕТ».
    /// </summary>
    public bool TryApply(string typed, out string target)
    {
        target = string.Empty;

        var key = typed?.Trim();
        if (string.IsNullOrEmpty(key)) return false;

        lock (_gate)
        {
            if (!_pairs.TryGetValue(key, out var stored)) return false;
            target = ApplyCase(key, stored);
            return true;
        }
    }

    public ForcedAddStatus Add(string typed, string target)
    {
        var left = typed?.Trim() ?? string.Empty;
        var right = target?.Trim() ?? string.Empty;

        if (!IsWord(left)) return ForcedAddStatus.NotTypedWord;
        if (!IsWord(right)) return ForcedAddStatus.NotTargetWord;

        if (left.Length > MaxWordLength) left = left[..MaxWordLength];
        if (right.Length > MaxWordLength) right = right[..MaxWordLength];

        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            return ForcedAddStatus.SameWord;

        lock (_gate)
        {
            if (_pairs.ContainsKey(left)) return ForcedAddStatus.Duplicate;
            _pairs[left] = right;
            return ForcedAddStatus.Added;
        }
    }

    public bool Remove(string typed)
    {
        var key = typed?.Trim();
        if (string.IsNullOrEmpty(key)) return false;

        lock (_gate) return _pairs.Remove(key);
    }

    /// <summary>Слово целиком из букв (латиница или кириллица) — иначе замена не сработает никогда.</summary>
    public static bool IsWord(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (value.Length > MaxWordLength) return false;

        foreach (var c in value)
        {
            if (!LayoutConverter.IsLetter(c)) return false;
        }

        return true;
    }

    private static string ApplyCase(string typed, string target)
    {
        if (target.Length == 0) return target;

        var letters = typed.Where(char.IsLetter).ToList();
        if (letters.Count == 0) return target;

        // Всё заглавными набрано — и результат заглавными.
        if (letters.All(char.IsUpper))
            return target.ToUpperInvariant();

        if (char.IsUpper(letters[0]))
            return char.ToUpperInvariant(target[0]) + target[1..];

        return target;
    }
}
