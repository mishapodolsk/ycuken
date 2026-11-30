using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using Ycuken.Core;
using Ycuken.Interop;

namespace Ycuken.Input;

/// <summary>Куда переводить выделенное: раскладка, в которой окажется результат.</summary>
public enum ConversionDirection
{
    /// <summary>Переводить нечего: в выделении нет ни одной буквы.</summary>
    None,

    ToRussian,
    ToEnglish,
}

/// <summary>
/// Перевод <b>выделенного</b> текста (клавиши Shift+Pause) в любом приложении.
///
/// Это прямая команда человека, а не догадка: здесь нет проверок «похоже ли на ошибку»,
/// а смешанный текст тоже переводится — каждая буква меняет раскладку. Поэтому оба
/// способа чтения выделения всегда доходят до замены, если текст вообще удалось прочитать.
///
/// Прочитать выделение можно двумя путями. Основной — UI Automation: у поля спрашивается
/// TextPattern, и текст приходит без буфера обмена. Если приложение такой поддержки не даёт,
/// работает запасной путь, тот же, что у человека: Ctrl+C и чтение буфера.
///
/// Замена всегда делается без буфера: Delete и посимвольная печать. Поэтому чужая вставка
/// в буфере обмена остаётся на месте (в запасном пути восстанавливается прежний текст).
///
/// Всё это медленное (сотни миллисекунд), поэтому работает отдельной нитью: системный
/// слушатель обязан отвечать мгновенно, иначе Windows исключает его из цепочки.
/// </summary>
public static class SelectionConverter
{
    public const int MaxLength = 5000;

    private static readonly TimeSpan CopyTimeout = TimeSpan.FromMilliseconds(900);

    // ----- Чистая логика: её проверяет Tools/ApiProbe -----

    /// <summary>Направление перевода по письменности выделенного.</summary>
    public static ConversionDirection DetectDirection(string text)
    {
        int latin = 0, cyrillic = 0;

        foreach (var c in text)
        {
            if (LayoutConverter.IsLatinLetter(c)) latin++;
            else if (LayoutConverter.IsCyrillicLetter(c)) cyrillic++;
        }

        if (latin == 0 && cyrillic == 0) return ConversionDirection.None;
        if (cyrillic == 0) return ConversionDirection.ToRussian;
        if (latin == 0) return ConversionDirection.ToEnglish;

        // Смешанный текст тоже переводим: каждая буква меняет раскладку. Раскладку
        // после замены выбираем по тому, каких букв в результате больше.
        return latin > cyrillic ? ConversionDirection.ToRussian : ConversionDirection.ToEnglish;
    }

    /// <summary>
    /// Перевод выделенного. null — переводить нечего (в тексте нет букв).
    ///
    /// Переводится всё, что было набрано: знак — это та же клавиша, и в чужой раскладке
    /// он означает букву («rj,ehf» → «кобура», «ghbdtn? vbh» → «привет, мир»).
    /// Исключение одно — пунктуация в самом конце: «ghbdtn,» это «привет,», а не «приветб».
    ///
    /// Смешанное выделение меняет раскладку у каждой буквы: переводить его в одну сторону
    /// нельзя, половина строки уже в нужной раскладке.
    /// </summary>
    public static string? ConvertText(string text, out ConversionDirection direction)
    {
        direction = DetectDirection(text);
        if (direction == ConversionDirection.None) return null;

        if (LayoutConverter.HasLatin(text) && LayoutConverter.HasCyrillic(text))
            return LayoutConverter.Flip(text);

        LayoutConverter.SplitTrailingPunctuation(text, out var core, out var suffix);
        if (core.Length == 0) return null;

        var convertedCore = direction == ConversionDirection.ToRussian
            ? LayoutConverter.ToRussian(core)
            : LayoutConverter.ToEnglish(core);

        return convertedCore + suffix;
    }

    /// <summary>Перевод строки печатается как CR — так его понимают и Win32-поля, и WPF.</summary>
    public static string NormalizeLineBreaks(string text) =>
        text.Replace("\r\n", "\r").Replace('\n', '\r');

    // ----- Живая работа -----

    /// <summary>
    /// Прочитать выделение в активном окне и заменить его переводом. Возвращается сразу:
    /// работа идёт на отдельной нити в STA (буфер обмена и UI Automation требуют его).
    /// </summary>
    public static void BeginConvert(IntPtr russianLayout, IntPtr englishLayout, Action<string> log)
    {
        if (russianLayout == IntPtr.Zero && englishLayout == IntPtr.Zero)
        {
            log("Выделенное: в системе нет раскладок RU/EN — нечего включать.");
            return;
        }

        var thread = new Thread(() => Run(russianLayout, englishLayout, log))
        {
            IsBackground = true,
            Name = "Перевод выделенного",
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void Run(IntPtr russianLayout, IntPtr englishLayout, Action<string> log)
    {
        var fromClipboard = false;
        string? previousClipboard = null;

        try
        {
            var text = ReadSelectionViaUia();

            if (string.IsNullOrEmpty(text))
            {
                fromClipboard = true;
                previousClipboard = TryGetClipboardText();

                // Человек ещё может держать Shift: тогда наш Ctrl+C уйдёт как Ctrl+Shift+C
                // и ничего не скопирует. Даём клавише отпуститься.
                Thread.Sleep(80);

                var before = NativeMethods.GetClipboardSequenceNumber();
                TextSender.SendControl(NativeMethods.VK_C);

                if (!WaitForClipboardChange(before, CopyTimeout))
                {
                    // Часть программ копирует не с первого раза (поле только что получило
                    // фокус) — второй раз через паузу дешевле, чем просить человека повторить.
                    TextSender.SendControl(NativeMethods.VK_C);

                    if (!WaitForClipboardChange(before, CopyTimeout))
                    {
                        log("Выделенное: ничего не выделено.");
                        return;
                    }
                }

                text = TryGetClipboardText();
            }

            if (string.IsNullOrEmpty(text))
            {
                log("Выделенное: в выделении нет текста.");
                return;
            }

            if (text.Length > MaxLength)
            {
                log($"Выделенное: длиннее {MaxLength} знаков — не трогаю.");
                return;
            }

            var converted = ConvertText(text, out var direction);
            if (converted is null)
            {
                log("Выделенное: нет букв — переводить нечего.");
                return;
            }

            if (converted == text)
            {
                log("Выделенное: текст уже в нужной раскладке.");
                return;
            }

            TextSender.SendVirtualKey(NativeMethods.VK_DELETE);
            Thread.Sleep(60);
            TextSender.SendText(NormalizeLineBreaks(converted));

            var target = direction == ConversionDirection.ToRussian ? russianLayout : englishLayout;
            if (target != IntPtr.Zero)
            {
                LayoutSwitcher.SwitchForeground(target);
                SwitchSound.Play();
            }

            log($"Выделенное: «{Shorten(text)}» → «{Shorten(converted)}»");
        }
        catch (Exception ex)
        {
            log("Выделенное: сбой — " + ex.Message);
        }
        finally
        {
            if (fromClipboard) RestoreClipboard(previousClipboard);
        }
    }

    private static string? ReadSelectionViaUia()
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null) return null;
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;

            var ranges = ((TextPattern)pattern).GetSelection();
            if (ranges is null || ranges.Length == 0) return null;

            var builder = new StringBuilder();
            foreach (var range in ranges)
            {
                var chunk = range?.GetText(MaxLength + 1);
                if (!string.IsNullOrEmpty(chunk)) builder.Append(chunk);
            }

            return builder.Length == 0 ? null : builder.ToString();
        }
        catch
        {
            // Приложение без TextPattern (или слишком медленное) — пойдём через Ctrl+C.
            return null;
        }
    }

    private static bool WaitForClipboardChange(uint before, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (NativeMethods.GetClipboardSequenceNumber() != before) return true;
            Thread.Sleep(30);
        }

        return NativeMethods.GetClipboardSequenceNumber() != before;
    }

    private static string? TryGetClipboardText()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (COMException)
            {
                // Буфер занят другой программой — подождём, это обычное дело.
                Thread.Sleep(40);
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }

    private static void RestoreClipboard(string? text)
    {
        if (text is null) return;

        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // Не смогли вернуть прежний текст — не повод считать перевод неудачным.
        }
    }

    private static string Shorten(string text)
    {
        var flat = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length <= 40 ? flat : flat[..40] + "…";
    }
}
