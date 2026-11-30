namespace Ycuken.Core;

/// <summary>
/// Ручное исправление слова человеком: что было на экране и что получилось.
///
/// Пара нужна окну быстрого добавления. Если человек третий раз подряд поправляет
/// слова клавишей Pause, приложение предлагает запомнить эти пары — тогда они
/// исправляются сами, и нажимать ничего не нужно.
/// </summary>
public readonly record struct ManualFix(string Typed, string Fixed, bool ToRussian, DateTime At)
{
    /// <summary>Почти уверенная замена: перевод на другую раскладку, знак в знак.</summary>
    public bool LooksLikeLayoutSwap => Typed.Length > 1 && Fixed.Length > 1;

    /// <summary>Подсказка для окна: куда переключаемся.</summary>
    public string Direction => ToRussian ? "RU" : "EN";
}
