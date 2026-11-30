using Ycuken.Input;

namespace Ycuken.Core;

/// <summary>
/// Решение «это слово набрано не в той раскладке?» и сам перевод.
///
/// Отдельный класс, потому что это единственная часть движка, которую можно проверить
/// без клавиатуры и окон: движок только передаёт сюда буфер слова и печатает результат.
///
/// Слово здесь — не только буквы: знак, который на другой раскладке был бы буквой
/// (запятая ↔ б, точка ↔ ю, «;» ↔ ж), входит в слово. Поэтому «rj,ehf» — одно слово,
/// и его перевод «кобура» получается целиком, а не кусками.
///
/// Решение симметрично: считается, насколько слово правдоподобно в своей раскладке
/// и насколько правдоподобен перевод в другой. Переводим, только если перевод
/// заметно правдоподобнее. Оценки живут в <see cref="LanguageModel"/>; пороги
/// подобраны на корпусе из 885 английских и 305 русских слов (Tools/CorpusProbe).
/// </summary>
public static class ConversionDecision
{
    /// <summary>Из одной-двух букв угадывать нечего: «я» и «z» одинаково законны.</summary>
    public const int MinWordLength = 3;

    /// <summary>Насколько правдоподобным должен быть перевод, чтобы его вообще рассматривать.</summary>
    public const double OtherThreshold = 0.70;

    /// <summary>Насколько неправдоподобным должно быть набранное: своя оценка не выше.</summary>
    public const double OwnCeiling = 0.85;

    /// <summary>Насколько перевод должен быть лучше набранного.</summary>
    public const double MinMargin = 0.20;

    /// <summary>
    /// Перевести слово, набранное не в той раскладке.
    /// </summary>
    /// <param name="token">Буфер слова: буквы и знаки внутри него, возможно с пунктуацией в конце.</param>
    /// <param name="converted">Что напечатать вместо него (с сохранённой хвостовой пунктуацией).</param>
    /// <param name="toRussian">Куда переключить раскладку: true — RU, false — EN.</param>
    public static bool TryConvert(string token, out string converted, out bool toRussian)
    {
        converted = string.Empty;
        toRussian = false;

        var decision = Evaluate(token);
        if (!decision.Convert) return false;

        converted = decision.Converted;
        toRussian = decision.Direction == ConversionDirection.ToRussian;
        return true;
    }

    /// <summary>Переводить ли латиницу в русскую раскладку.</summary>
    public static bool ShouldConvertLatinToRussian(string typed) =>
        Decide(typed) == ConversionDirection.ToRussian;

    /// <summary>Переводить ли кириллицу в английскую раскладку.</summary>
    public static bool ShouldConvertCyrillicToEnglish(string typed) =>
        Decide(typed) == ConversionDirection.ToEnglish;

    /// <summary>
    /// Куда переводить — и None, если переводить не надо.
    ///
    /// Направление в результате оценки заполнено всегда: оно нужно, чтобы объяснить
    /// отказ («похоже на перевод в EN, но разрыв мал»). Здесь же важен только ответ,
    /// поэтому без решения возвращается None — иначе «не переводить в RU» совпадало бы
    /// с «переводить в RU» и любой латинский текст считался бы ошибкой раскладки.
    /// </summary>
    public static ConversionDirection Decide(string token)
    {
        var result = Evaluate(token);
        return result.Convert ? result.Direction : ConversionDirection.None;
    }

    /// <summary>
    /// Полное решение с оценками: им пользуются и движок, и тесты. Оценки нужны не для
    /// работы, а чтобы при жалобе «не переключило» было видно, почему: слово показалось
    /// слишком русским, перевод — слишком неправдоподобным, или разрыв мал.
    /// </summary>
    public static ConversionDecisionResult Evaluate(string token)
    {
        if (string.IsNullOrEmpty(token)) return ConversionDecisionResult.None;

        // «ghbdtn,» — это «привет,»: запятая в конце фразы остаётся запятой.
        LayoutConverter.SplitTrailingPunctuation(token, out var core, out var suffix);
        if (core.Length == 0) return ConversionDecisionResult.None;

        if (LayoutConverter.IsLatinToken(core))
        {
            var own = LanguageModel.EnglishScore(core);            // какова латиница как английское слово
            var convertedCore = LayoutConverter.ToRussian(core);
            var other = LanguageModel.RussianScore(convertedCore); // каков перевод как русское слово

            return Judge(core.Length, own, other, ConversionDirection.ToRussian, convertedCore + suffix);
        }

        if (LayoutConverter.IsCyrillicToken(core))
        {
            var own = LanguageModel.RussianScore(core);
            var convertedCore = LayoutConverter.ToEnglish(core);
            var other = LanguageModel.EnglishScore(convertedCore);

            return Judge(core.Length, own, other, ConversionDirection.ToEnglish, convertedCore + suffix);
        }

        return ConversionDecisionResult.None;
    }

    private static ConversionDecisionResult Judge(
        int length,
        double own,
        double other,
        ConversionDirection direction,
        string converted)
    {
        var convert = length >= MinWordLength
                      && other >= OtherThreshold
                      && own <= OwnCeiling
                      && other - own >= MinMargin;

        return new ConversionDecisionResult(convert, direction, converted, own, other);
    }
}

/// <summary>Что решили и почему: оценки сохранены для журнала и тестов.</summary>
public readonly record struct ConversionDecisionResult(
    bool Convert,
    ConversionDirection Direction,
    string Converted,
    double OwnScore,
    double OtherScore)
{
    public static ConversionDecisionResult None =>
        new(false, ConversionDirection.None, string.Empty, 0, 0);

    /// <summary>Строка для журнала: видно, какое слово, куда и с какими оценками.</summary>
    public string Describe() =>
        $"своя {OwnScore:F2}, чужая {OtherScore:F2}, разрыв {OtherScore - OwnScore:F2}";
}
