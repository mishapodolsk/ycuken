using System.Text;

namespace Ycuken.Core;

/// <summary>Язык, который умеет оценивать эта модель.</summary>
public enum TextLanguage
{
    Russian,
    English,
}

/// <summary>
/// Насколько строка правдоподобна как слово живого языка.
///
/// Зачем это нужно. «Слово набрано не в той раскладке» — это вопрос сравнения двух
/// строк: что видно на экране и что получится после перевода. Прежняя проверка
/// сравнивала две константы (0,75 по умолчанию для русского и 0,70 для английского)
/// и почти ничего не говорила о самом слове: английское слово, набранное при русской
/// раскладке, получало по русской шкале «нормально», и переход к английскому не
/// срабатывал. Здесь оценка строится из двух измерений, которые действительно
/// отличают один язык от другого.
///
/// 1. Частоты букв. Английское слово, прошедшее через русскую раскладку, состоит
///    из непривычных для русского букв: «a» становится «ф» (0,25% всех букв),
///    «o» — «щ» (0,38%), «i» — «ш» (0,53%). В живом русском слове столько редких
///    букв подряд не встречается. Обратно: латинская запись русского слова полна
///    «j» (0,1%), «q» (0,1%), «[», «;», «`» — в английском их почти нет.
/// 2. Пары букв. Здесь ловится то, что частоты пропускают: «ghbdtn» по отдельным
///    буквам выглядит сносно, но пар «hb», «bd», «dt», «tn» в английском нет.
///
/// Оценки нормированы в 0..1 и сопоставимы между языками, поэтому решение
/// принимается сравнением: «насколько это похоже на язык X» против «насколько
/// это похоже на язык Y». Таблицы частот и пар посчитаны по корпусу, а не
/// придуманы: см. Tools/BigramGen.
/// </summary>
public static class LanguageModel
{
    /// <summary>
    /// Частоты букв русского языка, процент от всех букв текста (сумма ≈ 100).
    /// Обычные корпусные данные, они же в любом учебнике частотного анализа.
    /// </summary>
    private const string RussianLetterFrequencies =
        "о10,97 е8,45 а8,01 и7,35 н6,70 т6,26 с5,47 р4,73 в4,54 л4,40 к3,49 м3,21 д2,98 " +
        "п2,81 у2,62 я2,01 ы1,90 ь1,74 г1,70 з1,65 б1,59 ч1,44 й1,21 х0,97 ж0,94 ш0,73 " +
        "ю0,64 ц0,48 щ0,36 э0,32 ф0,26 ъ0,04 ё0,04";

    /// <summary>Частоты букв английского языка, процент от всех букв текста.</summary>
    private const string EnglishLetterFrequencies =
        "e12,70 t9,06 a8,17 o7,51 i6,97 n6,75 s6,33 h6,09 r5,99 d4,25 l4,03 c2,78 u2,76 " +
        "m2,41 w2,36 f2,23 g2,02 y1,97 p1,93 b1,49 v0,98 k0,77 j0,15 x0,15 q0,10 z0,07";

    // Таблицы пар лежат в отдельном сгенерированном файле: руками их не правят,
    // а пересчитывают по корпусу — Tools/BigramGen, см. LanguagePairs.Generated.cs.
    private static readonly HashSet<string> RussianPairSet = ParsePairs(LanguagePairs.Russian);
    private static readonly HashSet<string> EnglishPairSet = ParsePairs(LanguagePairs.English);

    /// <summary>
    /// Буква чужой азбуки в слове — почти приговор: «привет» латиницей содержит «ы», «ю»,
    /// но английское слово русских букв не содержит вовсе.
    /// </summary>
    private const double ForeignLetterProbability = 0.00001;

    /// <summary>Веса двух измерений: частоты букв и пары. Проверены на корпусе.</summary>
    private const double LetterWeight = 0.55;
    private const double PairWeight = 0.45;

    /// <summary>
    /// Какой средней логарифмической вероятности соответствует 0 и 1.
    /// Живой текст даёт около ln(0,05) ≈ -3,0 на букву; −5,0 — уже мусор.
    /// </summary>
    private const double ScoreFloor = -5.0;
    private const double ScoreSpan = 2.2;

    private static readonly Dictionary<char, double> RussianLetters = ParseFrequencies(RussianLetterFrequencies);
    private static readonly Dictionary<char, double> EnglishLetters = ParseFrequencies(EnglishLetterFrequencies);

    private static readonly HashSet<string> RussianWords = new(StringComparer.Ordinal)
    {
        "и", "в", "во", "не", "что", "он", "на", "я", "с", "со", "как", "а", "то", "все", "она",
        "так", "его", "но", "да", "ты", "к", "у", "же", "вы", "за", "бы", "по", "только", "ее",
        "мне", "было", "вот", "от", "меня", "еще", "нет", "о", "из", "ему", "теперь", "когда",
        "даже", "ну", "вдруг", "ли", "если", "уже", "или", "ни", "быть", "был", "него", "до",
        "вас", "опять", "уж", "вам", "ведь", "там", "потом", "себя", "ничего", "ей", "может",
        "они", "тут", "где", "есть", "надо", "ней", "для", "мы", "тебя", "их", "чем", "была",
        "сам", "чтоб", "без", "будто", "чего", "раз", "тоже", "себе", "под", "будет", "тогда",
        "кто", "этот", "того", "потому", "этого", "какой", "совсем", "ним", "здесь", "этом",
        "один", "почти", "мой", "тем", "чтобы", "нее", "сейчас", "были", "куда", "зачем",
        "всех", "никогда", "можно", "при", "наконец", "два", "об", "другой", "хоть", "после",
        "над", "больше", "тот", "через", "эти", "нас", "про", "всего", "них", "какая", "много",
        "разве", "три", "эту", "моя", "впрочем", "хорошо", "свою", "этой", "перед", "иногда",
        "лучше", "чуть", "том", "нельзя", "такой", "им", "более", "всегда", "конечно", "всю",
        "между", "привет", "здравствуйте", "спасибо", "пожалуйста", "извини", "извините",
        "пока", "дела", "буду", "хочу", "хочешь", "можем", "можешь", "нужно", "сегодня",
        "завтра", "вчера", "очень", "также", "ещё", "снова", "часто", "редко", "быстро",
        "медленно", "плохо", "нормально", "отлично", "супер", "класс", "думаю", "знаю",
        "вижу", "слышу", "говорю", "сказал", "сказала", "сделал", "сделать", "работа",
        "работаю", "время", "день", "ночь", "утро", "вечер", "город", "дом", "рука", "нога",
        "голова", "жизнь", "мир", "слово", "текст", "книга", "стол", "дверь", "окно", "машина",
        "дорога", "школа", "урок", "язык", "звук", "свет", "вода", "земля", "небо", "солнце",
        "луна", "звезда", "человек", "люди", "друг", "семья", "мама", "папа", "сын", "дочь",
        "брат", "сестра", "дети", "ребенок", "муж", "жена", "любовь", "добро", "зло", "вопрос",
        "ответ", "проблема", "решение", "пример", "программа", "компьютер", "интернет",
    };

    private static readonly HashSet<string> EnglishWords = new(StringComparer.Ordinal)
    {
        "the", "of", "and", "a", "to", "in", "is", "you", "that", "it", "he", "was", "for", "on",
        "are", "as", "with", "his", "they", "i", "at", "be", "this", "have", "from", "or", "one",
        "had", "by", "word", "but", "not", "what", "all", "were", "we", "when", "your", "can",
        "said", "there", "use", "an", "each", "which", "she", "do", "how", "their", "if", "will",
        "up", "other", "about", "out", "many", "then", "them", "these", "so", "some", "her",
        "would", "make", "like", "him", "into", "time", "has", "look", "two", "more", "write",
        "go", "see", "number", "no", "way", "could", "people", "my", "than", "first", "water",
        "been", "call", "who", "oil", "its", "now", "find", "long", "down", "day", "did", "get",
        "come", "made", "may", "part", "over", "new", "sound", "take", "only", "little", "work",
        "know", "place", "year", "live", "me", "back", "give", "most", "very", "after", "thing",
        "our", "just", "name", "good", "sentence", "man", "think", "say", "great", "where",
        "help", "through", "much", "before", "line", "right", "too", "mean", "old", "any",
        "same", "tell", "boy", "follow", "came", "want", "show", "also", "around", "form",
        "three", "small", "set", "put", "end", "does", "another", "well", "large", "must",
        "big", "even", "such", "because", "turn", "here", "why", "ask", "went", "men", "read",
        "need", "land", "different", "home", "us", "move", "try", "kind", "hand", "picture",
        "again", "change", "off", "play", "spell", "air", "away", "animal", "house", "point",
        "page", "letter", "mother", "answer", "found", "study", "still", "learn", "should",
        "america", "world", "hello", "thanks", "please", "sorry", "yes", "no", "okay", "test",
        "example", "program", "computer", "internet", "keyboard", "language", "error", "file",
        "text", "word", "message", "system", "window", "button", "screen", "mouse", "start",
        "stop", "open", "close", "save", "delete", "update", "install", "download", "upload",
        "quick", "brown", "fox", "jumps", "lazy", "dog", "cat", "house", "tree", "book",
        "project", "browser", "password", "account", "email", "server", "client", "report",
        "meeting", "company", "government", "information", "development", "international",
        "different", "because", "between", "important", "question", "answer",
    };

    /// <summary>Оценка 0..1: насколько строка похожа на слово этого языка.</summary>
    public static double Score(string word, TextLanguage language)
    {
        if (string.IsNullOrWhiteSpace(word)) return 0;

        var text = word.Trim().ToLowerInvariant();
        var letters = language == TextLanguage.Russian ? RussianLetters : EnglishLetters;
        var pairs = language == TextLanguage.Russian ? RussianPairSet : EnglishPairSet;
        var known = language == TextLanguage.Russian ? RussianWords : EnglishWords;
        Func<char, bool> own = language == TextLanguage.Russian ? IsRussianLetter : IsEnglishLetter;

        double logSum = 0;
        var counted = 0;
        var pairHits = 0;
        var pairCount = 0;
        char? previous = null;
        var scriptLetters = new StringBuilder(text.Length);

        foreach (var c in text)
        {
            if (own(c))
            {
                logSum += Math.Log(letters[c]);
                counted++;
                scriptLetters.Append(c);

                if (previous is { } prev)
                {
                    pairCount++;
                    if (pairs.Contains(string.Concat(prev, c))) pairHits++;
                }

                previous = c;
                continue;
            }

            // Буква чужой азбуки: латиница в русском слове и наоборот.
            if (IsLetter(c))
            {
                logSum += Math.Log(ForeignLetterProbability);
                counted++;
                previous = null;
                continue;
            }

            // Знак внутри слова. Апостроф и дефис бывают и в живом языке («don't»);
            // запятая, точка с запятой, «[», «`» — нет: они появляются только тогда,
            // когда слово набрано не в той раскладке.
            if (c is '\'' or '’' or '-')
            {
                previous = null;
                continue;
            }

            logSum += Math.Log(ForeignLetterProbability);
            counted++;
            previous = null;
        }

        if (counted == 0) return 0;

        var lettersScore = Clamp01((logSum / counted - ScoreFloor) / ScoreSpan);
        var pairScore = pairCount == 0 ? 0.5 : (double)pairHits / pairCount;
        var score = LetterWeight * lettersScore + PairWeight * pairScore;

        // Слов без гласных не бывает ни в русском, ни в английском. Набор вида «ntcn»
        // («тест» на английской раскладке) по отдельным буквам и парам выглядит сносно,
        // но гласных в нём нет вовсе — это и есть решающий признак.
        var vowelRatio = VowelRatio(scriptLetters.ToString());
        if (vowelRatio <= 0) score = Math.Min(score, 0.15);
        else if (vowelRatio < 0.2) score = Math.Min(score, 0.45);

        // Знакомое слово не должно проигрывать модели: «ещё» и «мы» — слова, даже короткие.
        if (known.Contains(text)) score = Math.Max(score, 0.97);

        return Clamp01(score);
    }

    public static double RussianScore(string word) => Score(word, TextLanguage.Russian);

    public static double EnglishScore(string word) => Score(word, TextLanguage.English);

    /// <summary>
    /// Доля гласных среди букв (0..1) — грубая, но полезная мера: в живом слове их
    /// обычно от трети до половины, а набор вида «тсхн» гласных не имеет вовсе.
    /// </summary>
    public static double VowelRatio(string s)
    {
        int letters = 0, vowels = 0;

        foreach (var c in s)
        {
            var lower = char.ToLowerInvariant(c);
            if (!char.IsLetter(lower)) continue;

            letters++;
            if ("aeiouyаеёиоуыэюя".Contains(lower)) vowels++;
        }

        return letters == 0 ? 0 : (double)vowels / letters;
    }

    public static bool IsRussianLetter(char c) => c is >= 'а' and <= 'я' or 'ё';

    public static bool IsEnglishLetter(char c) => c is >= 'a' and <= 'z';

    private static bool IsLetter(char c) => IsRussianLetter(c) || IsEnglishLetter(c);

    private static double Clamp01(double value) => Math.Clamp(value, 0, 1);

    /// <summary>Разобрать «о10,97 е8,45» в вероятности. Запятая — десятичный разделитель.</summary>
    private static Dictionary<char, double> ParseFrequencies(string table)
    {
        var raw = new List<(char Letter, double Percent)>();
        var total = 0.0;

        foreach (var token in table.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length < 2) continue;

            var letter = token[0];
            var value = double.Parse(token[1..].Replace(',', '.'),
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture);

            raw.Add((letter, value));
            total += value;
        }

        var result = new Dictionary<char, double>(raw.Count);
        foreach (var (letter, percent) in raw)
            result[letter] = percent / total;

        return result;
    }

    private static HashSet<string> ParsePairs(string table) =>
        new(table.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    /// <summary>Для диагностики в тестах: сколько пар в таблице.</summary>
    public static int RussianPairCount => RussianPairSet.Count;

    public static int EnglishPairCount => EnglishPairSet.Count;

    /// <summary>Пробник: строки, собранные из таблиц, чтобы тест ловил опечатку в них.</summary>
    public static string DebugDump()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"RU letters: {RussianLetters.Count}, pairs: {RussianPairSet.Count}");
        sb.AppendLine($"EN letters: {EnglishLetters.Count}, pairs: {EnglishPairSet.Count}");

        var totalRu = RussianLetters.Values.Sum();
        var totalEn = EnglishLetters.Values.Sum();
        sb.AppendLine($"RU сумма вероятностей {totalRu:F3}, EN {totalEn:F3}");
        return sb.ToString();
    }
}
