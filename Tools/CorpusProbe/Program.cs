using System.IO;
using System.Text;
using Ycuken.Core;
using Ycuken.Input;

// Точность определения «набрано не в той раскладке» на корпусе слов.
//
// Направление 1: человек печатает английское слово, а раскладка русская —
//   на экране «фищге», ожидаем «about» и переключение на EN.
// Направление 2: человек печатает русское слово, а раскладка английская —
//   на экране «ghbdtn», ожидаем «привет» и переключение на RU.
//
// Корпус лежит в Tools/data по одному слову в строке: его можно пополнять.
// Тест падает, если точность упала ниже порога или правильный текст начали
// переключать — именно это и было жалобой на версию 0.7.
//
// Запуск: dotnet run --project Tools/CorpusProbe [-- путь/к/Tools/data] [--sweep]

Console.OutputEncoding = Encoding.UTF8;

var paths = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
var sweep = args.Contains("--sweep", StringComparer.Ordinal);

var dataDir = paths.Length > 0
    ? paths[0]
    : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "data");

var englishWords = ReadWords(Path.Combine(dataDir, "english-words.txt"));
var russianWords = ReadWords(Path.Combine(dataDir, "russian-words.txt"));

if (englishWords.Count == 0 || russianWords.Count == 0)
{
    Console.Error.WriteLine($"Нет корпуса в {Path.GetFullPath(dataDir)}");
    return 2;
}

// Короткие слова (1–2 буквы) программа намеренно не переключает: угадывать нечего.
// В точности они не участвуют, но проверяются отдельно — на них нельзя ошибаться.
var latinCases = russianWords
    .Select(word => MakeCase(word, LayoutConverter.ToEnglish(word), typedIsCyrillic: false))
    .ToList();

var cyrillicCases = englishWords
    .Select(word => MakeCase(word, LayoutConverter.ToRussian(word), typedIsCyrillic: true))
    .ToList();

// Правильно набранный текст: его переключать нельзя ни при каких условиях.
var latinInput = englishWords.Select(word => MakeCase(word, word, typedIsCyrillic: false)).ToList();
var cyrillicInput = russianWords.Select(word => MakeCase(word, word, typedIsCyrillic: true)).ToList();

var failures = 0;

// --- Точность в двух направлениях ---------------------------------------------
var cyrRecall = Recall(cyrillicCases);
var latLong = latinCases.Where(c => c.Typed.Length >= ConversionDecision.MinWordLength).ToList();
var latRecall = Recall(latLong);

Report("EN текст при русской раскладке", cyrRecall, cyrillicCases.Count, "не меньше 93%");
Require("EN текст при русской раскладке", cyrRecall >= 93.0);

Report("RU текст при английской раскладке", latRecall, latLong.Count, "не меньше 92%");
Require("RU текст при английской раскладке", latRecall >= 92.0);

// --- Правильный ввод не трогаем ------------------------------------------------
var latinFalse = latinInput.Count(Converts);
var cyrFalse = cyrillicInput.Count(Converts);

Require("правильная латиница не переключается", latinFalse == 0);
Require("правильная кириллица не переключается", cyrFalse == 0);

// --- Отдельно про жалобу: список слов, на которых ошибались --------------------
// Это те же слова, что и в старом «Авто:» блоке, но направление проверяется
// в обе стороны одним и тем же кодом.
var complain = new[] { "hello", "world", "computer", "windows", "keyboard", "project", "message", "report" };
var complainBroken = complain
    .Where(word =>
    {
        var typed = LayoutConverter.ToRussian(word);
        var result = ConversionDecision.Evaluate(typed);
        return !result.Convert
               || result.Direction != ConversionDirection.ToEnglish
               || !string.Equals(result.Converted, word, StringComparison.Ordinal);
    })
    .ToList();

Require("слова из жалобы исправляются", complainBroken.Count == 0,
    complainBroken.Count == 0 ? string.Empty : string.Join(", ", complainBroken));

// --- Подробности промахов (только при --sweep) --------------------------------
if (sweep)
{
    Console.WriteLine();
    Console.WriteLine("Подбор порогов: перевод, если чужая >= T, своя <= C, разрыв >= M");
    Console.WriteLine("  C     T     M    | EN-текст | RU-текст | ложн.L | ложн.C");

    foreach (var ceiling in new[] { 0.70, 0.85, 0.90 })
    {
        foreach (var threshold in new[] { 0.68, 0.70, 0.72, 0.75 })
        {
            foreach (var margin in new[] { 0.15, 0.18, 0.20, 0.22, 0.25 })
            {
                double A(Case c) => 100.0 * CountConverted(cyrillicCases, threshold, ceiling, margin) / cyrillicCases.Count;
                double B(Case c) => 100.0 * CountConverted(latLong, threshold, ceiling, margin) / latLong.Count;
                var fa = CountConverted(latinInput, threshold, ceiling, margin);
                var fb = CountConverted(cyrillicInput, threshold, ceiling, margin);

                Console.WriteLine($"  {ceiling:F2}  {threshold:F2}  {margin:F2}  | {A(null),7:F1}% | {B(null),7:F1}% | {fa,4}   | {fb,4}");
            }
        }
    }

    Console.WriteLine();
    Console.WriteLine("Промахи EN-текста:");
    foreach (var miss in cyrillicCases.Where(c => !Converts(c)).Take(30))
        Console.WriteLine($"  {miss.Word} ({miss.Typed}): {ConversionDecision.Evaluate(miss.Typed).Describe()}");

    Console.WriteLine("Промахи RU-текста (слова от трёх букв):");
    foreach (var miss in latLong.Where(c => !Converts(c)).Take(30))
        Console.WriteLine($"  {miss.Word} ({miss.Typed}): {ConversionDecision.Evaluate(miss.Typed).Describe()}");
}

Console.WriteLine();
Console.WriteLine(failures == 0
    ? $"ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ ({englishWords.Count} английских и {russianWords.Count} русских слов)"
    : $"ПРОВАЛЕНО ПРОВЕРОК: {failures}");

return failures == 0 ? 0 : 1;

// --- helpers --------------------------------------------------------------------

static List<string> ReadWords(string path)
{
    if (!File.Exists(path)) return new List<string>();

    return File.ReadAllText(path)
        .Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(word => word.Trim().ToLowerInvariant())
        .Where(word => word.Length > 0)
        .ToList();
}

/// <summary>
/// Случай проверки: что видно на экране, ожидаемый результат и признак направления.
/// Обе оценки считаются от того, что на экране: «своя» — похоже ли набранное на язык
/// своей раскладки, «чужая» — похож ли перевод на язык, в который переводим.
/// </summary>
static Case MakeCase(string word, string typed, bool typedIsCyrillic) => typedIsCyrillic
    ? new Case(word, typed, LanguageModel.RussianScore,
        token => LanguageModel.EnglishScore(LayoutConverter.ToEnglish(token)))
    : new Case(word, typed, LanguageModel.EnglishScore,
        token => LanguageModel.RussianScore(LayoutConverter.ToRussian(token)));

static bool Converts(Case c)
{
    if (c.Typed.Length < ConversionDecision.MinWordLength) return false;
    if (c.Own(c.Typed) > ConversionDecision.OwnCeiling) return false;

    var other = c.Other(c.Typed);
    return other >= ConversionDecision.OtherThreshold
           && other - c.Own(c.Typed) >= ConversionDecision.MinMargin;
}

static double Recall(List<Case> cases) =>
    cases.Count == 0 ? 0 : 100.0 * cases.Count(Converts) / cases.Count;

static int CountConverted(List<Case> cases, double threshold, double ceiling, double margin) =>
    cases.Count(c =>
    {
        if (c.Typed.Length < 3) return false;
        var own = c.Own(c.Typed);
        var other = c.Other(c.Typed);
        return other >= threshold && own <= ceiling && other - own >= margin;
    });

static void Report(string title, double percent, int total, string requirement)
{
    Console.WriteLine($"{title}: {percent:F1}% ({total} слов, требование {requirement})");
}

void Require(string title, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {title} {detail}".TrimEnd());
    if (!condition) failures++;
}

/// <summary>Случай проверки: исходное слово, что видно на экране и две оценки.</summary>
internal sealed record Case(string Word, string Typed, Func<string, double> Own, Func<string, double> Other);
