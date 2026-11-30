namespace Ycuken.Core;

/// <summary>
/// Слова, которые движок не переключает. Список пополняется двумя путями:
/// руками (UI или settings.json) и сам — когда человек повторно отменяет автоправку
/// (нажал Pause и вернул текст как было).
/// </summary>
public sealed class ExceptionBook
{
    /// <summary>Сколько отмен подряд нужно, чтобы слово ушло в исключения.</summary>
    public const int LearnThreshold = 2;

    /// <summary>Сколько живёт «след» автоправки, в течение которого Pause считается её отменой.</summary>
    public static readonly TimeSpan RevertWindow = TimeSpan.FromSeconds(8);

    private const int MaxWordLength = 64;

    private readonly object _gate = new();
    private readonly HashSet<string> _words = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _reverts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTime> _clock;

    private string? _typed;
    private string? _converted;
    private DateTime _convertedAt;

    public ExceptionBook(Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public int Count
    {
        get
        {
            lock (_gate) return _words.Count;
        }
    }

    /// <summary>Слова в том виде, в каком они набираются (без учёта регистра).</summary>
    public IReadOnlyList<string> Words
    {
        get
        {
            lock (_gate)
            {
                return _words
                    .OrderBy(word => word, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }
    }

    public bool IsExcluded(string word)
    {
        var normalized = Normalize(word);
        if (normalized is null) return false;

        lock (_gate) return _words.Contains(normalized);
    }

    public bool Add(string word)
    {
        var normalized = Normalize(word);
        if (normalized is null) return false;

        lock (_gate)
        {
            var added = _words.Add(normalized);
            _reverts.Remove(normalized);
            return added;
        }
    }

    public bool Remove(string word)
    {
        var normalized = Normalize(word);
        if (normalized is null) return false;

        lock (_gate)
        {
            _reverts.Remove(normalized);
            return _words.Remove(normalized);
        }
    }

    /// <summary>Запомнить удачную автоправку — по ней потом распознаётся отмена.</summary>
    public void NoteAutoConversion(string typed, string converted)
    {
        lock (_gate)
        {
            _typed = typed;
            _converted = converted;
            _convertedAt = _clock();
        }
    }

    /// <summary>
    /// Человек поправил слово вручную. Если это возврат к тому, что он набирал до автоправки,
    /// и так повторяется — слово попадает в исключения.
    /// </summary>
    public LearnOutcome NoteManualConversion(string from, string to)
    {
        lock (_gate)
        {
            if (_typed is null || _converted is null) return default;
            if (_clock() - _convertedAt > RevertWindow)
            {
                ForgetUnsafe();
                return default;
            }

            if (!Same(_converted, from) || !Same(_typed, to))
            {
                // Человек поправил другое слово — отменой нашей правки это уже не считается.
                ForgetUnsafe();
                return default;
            }

            var word = _typed;
            ForgetUnsafe();

            var count = (_reverts.TryGetValue(word, out var seen) ? seen : 0) + 1;
            if (count < LearnThreshold)
            {
                _reverts[word] = count;
                return new LearnOutcome(count, false, word);
            }

            _reverts.Remove(word);
            _words.Add(word);
            return new LearnOutcome(count, true, word);
        }
    }

    /// <summary>Забыть последнюю автоправку: следующая отмена уже не будет с ней связана.</summary>
    public void ForgetAutoConversion()
    {
        lock (_gate) ForgetUnsafe();
    }

    private void ForgetUnsafe()
    {
        _typed = null;
        _converted = null;
    }

    private static string? Normalize(string? word)
    {
        var trimmed = word?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > MaxWordLength) trimmed = trimmed[..MaxWordLength];
        return trimmed;
    }

    private static bool Same(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Итог ручной правки с точки зрения обучения: сколько раз отменяли и выучили ли слово.</summary>
public readonly record struct LearnOutcome(int RevertCount, bool Learned, string? Word);
