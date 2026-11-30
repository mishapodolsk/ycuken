using System.Diagnostics;
using System.Text;
using Ycuken.Input;
using Ycuken.Interop;

namespace Ycuken.Core;

/// <summary>
/// То, что движок делает с экраном: стереть, напечатать, переключить раскладку.
/// Отделено интерфейсом, чтобы весь путь «клавиши → решение → замена» проверялся
/// без живой клавиатуры: тест подставляет сюда записывающую заглушку.
/// </summary>
internal interface IEngineOutput
{
    void SendBackspaces(int count);

    void SendText(string text);

    void SendVirtualKey(uint vk);

    void SwitchLayout(IntPtr hkl);
}

/// <summary>Настоящий вывод: Windows через SendInput и WM_INPUTLANGCHANGEREQUEST.</summary>
internal sealed class WindowsEngineOutput : IEngineOutput
{
    public void SendBackspaces(int count) => TextSender.SendBackspaces(count);

    public void SendText(string text) => TextSender.SendText(text);

    public void SendVirtualKey(uint vk) => TextSender.SendVirtualKey(vk);

    public void SwitchLayout(IntPtr hkl) => LayoutSwitcher.SwitchForeground(hkl);
}

/// <summary>
/// Ядро: системный слушатель клавиатуры, накопление слова, определение «неправильной» раскладки,
/// автопереключение с конвертацией уже набранного текста и горячие клавиши.
/// </summary>
public sealed class SwitcherEngine : IDisposable
{
    private const int MaxLineBuffer = 512;

    /// <summary>Буфер слова ограничен: в него входят и знаки внутри слова, а не только буквы.</summary>
    private const int MaxWordBuffer = 128;

    /// <summary>Диагностический режим сквозного теста (Tools/TypeProbe).</summary>
    private static readonly bool TestMode =
        Environment.GetEnvironmentVariable("YCUKEN_TEST_INPUT") == "1";

    private readonly KeyboardListener _listener = new();
    private readonly PasswordDetector _passwordDetector = new();
    private readonly byte[] _keyState = new byte[256];
    private readonly StringBuilder _word = new();
    private readonly StringBuilder _line = new();
    private readonly ExceptionBook _exceptions = new();
    private readonly ForcedReplacements _forced = new();

    private readonly HashSet<string> _excludedProcesses = new(StringComparer.OrdinalIgnoreCase);

    private readonly IEngineOutput _output;
    private readonly Func<uint, uint, char?> _charReader;
    private readonly Func<IntPtr> _foregroundWindow;

    private IntPtr _ruHkl = IntPtr.Zero;
    private IntPtr _enHkl = IntPtr.Zero;
    private IntPtr _lastForeground = IntPtr.Zero;
    private uint _ownProcessId;
    private uint _suppressKeyUpVk;
    private bool _foregroundExcluded;

    public bool Enabled { get; set; } = true;

    /// <summary>Автоматически исправлять слово при вводе разделителя.</summary>
    public bool AutoConvert { get; set; } = true;

    /// <summary>
    /// Горячие клавиши. Задаются настройками, а не зашиты: у людей разные привычки,
    /// а Pause, Alt+Pause и Shift+Pause в некоторых программах заняты.
    /// </summary>
    public List<HotkeyBinding> KeyBindings { get; set; } = Hotkeys.Defaults();

    public IntPtr RussianLayout => _ruHkl;
    public IntPtr EnglishLayout => _enHkl;

    public bool IsRunning => _listener.IsListening;

    public bool RussianLayoutAvailable => _ruHkl != IntPtr.Zero;
    public bool EnglishLayoutAvailable => _enHkl != IntPtr.Zero;

    /// <summary>Слова, которые не переключаем, и память об отменённых автоправках.</summary>
    public ExceptionBook Exceptions => _exceptions;

    /// <summary>Слова, которые переключаем всегда, не спрашивая подсказку.</summary>
    public ForcedReplacements Forced => _forced;

    public event Action<string>? Log;
    public event Action? StateChanged;

    /// <summary>Список исключений изменился — пора сохранить настройки.</summary>
    public event Action? ExceptionsChanged;

    /// <summary>Список принудительных замен изменился — пора сохранить настройки.</summary>
    public event Action? ForcedChanged;

    /// <summary>
    /// Человек исправил слово вручную (обычно клавишей Pause). Из этих исправлений
    /// окно быстрого добавления берёт пары «что набрали — что получилось»: человек
    /// уже показал, как надо, осталось предложить это запомнить.
    /// </summary>
    public event Action<ManualFix>? ManualFixMade;

    private readonly Queue<ManualFix> _recentFixes = new();

    /// <summary>Последние ручные исправления, свежие в конце.</summary>
    public IReadOnlyCollection<ManualFix> RecentFixes => _recentFixes;

    public SwitcherEngine() : this(new WindowsEngineOutput(), null)
    {
    }

    /// <summary>
    /// Сборка для проверки без клавиатуры: <paramref name="output"/> записывает то, что
    /// движок собирался напечатать, а <paramref name="charReader"/> подменяет раскладку.
    /// </summary>
    internal SwitcherEngine(
        IEngineOutput output,
        Func<uint, uint, char?>? charReader = null,
        Func<IntPtr>? foregroundWindow = null)
    {
        _output = output;
        _charReader = charReader ?? ((vk, scan) => ToChar(vk, scan));
        _foregroundWindow = foregroundWindow ?? NativeMethods.GetForegroundWindow;
        _ownProcessId = (uint)Environment.ProcessId;

        // Раскладки нужны, чтобы замена вообще могла состояться; слушатель для этого не нужен.
        DiscoverLayouts();
    }

    /// <summary>Проверка движка без клавиатуры: обработать одно нажатие (использует ApiProbe).</summary>
    internal bool ProcessKey(RawKeyEventArgs e) => OnKeyEvent(e);

    public void AddExcludedProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;
        if (_excludedProcesses.Add(processName.Trim()))
            ExceptionsChanged?.Invoke();
    }

    public bool RemoveExcludedProcess(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return false;
        if (!_excludedProcesses.Remove(processName.Trim())) return false;

        ExceptionsChanged?.Invoke();
        return true;
    }

    public IReadOnlyCollection<string> ExcludedProcesses => _excludedProcesses;

    public void AddExcludedWord(string word)
    {
        if (!_exceptions.Add(word)) return;

        // Слово не может быть и исключением, и принудительной заменой: побеждает последнее действие.
        if (_forced.Remove(word))
        {
            Log?.Invoke($"«{word.Trim()}» убрано из принудительных замен: теперь это исключение.");
            ForcedChanged?.Invoke();
        }

        Log?.Invoke($"Исключение: «{word.Trim()}» — не переключаю.");
        ExceptionsChanged?.Invoke();
    }

    public bool RemoveExcludedWord(string word)
    {
        if (!_exceptions.Remove(word)) return false;
        Log?.Invoke($"Из исключений убрано: «{word.Trim()}».");
        ExceptionsChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Добавить принудительную замену: набрали <paramref name="typed"/> — печатаем
    /// <paramref name="target"/>, не спрашивая эвристику.
    /// </summary>
    public ForcedAddOutcome AddForcedPair(string typed, string target)
    {
        var status = _forced.Add(typed, target);
        if (status != ForcedAddStatus.Added) return new ForcedAddOutcome(status, false);

        var removedException = _exceptions.Remove(typed);
        if (removedException)
            Log?.Invoke($"«{typed.Trim()}» убрано из исключений: теперь это принудительная замена.");

        Log?.Invoke($"Принудительно: «{typed.Trim()}» → «{target.Trim()}».");
        ForcedChanged?.Invoke();

        return new ForcedAddOutcome(status, removedException);
    }

    public bool RemoveForcedPair(string typed)
    {
        if (!_forced.Remove(typed)) return false;
        Log?.Invoke($"Принудительная замена убрана: «{typed.Trim()}».");
        ForcedChanged?.Invoke();
        return true;
    }

    public void Start()
    {
        LayoutSwitcher.Log = message => Log?.Invoke(message);

        DiscoverLayouts();
        InitializeKeyState();
        _listener.KeyEvent += OnKeyEvent;
        _listener.Start();

        Log?.Invoke($"Служба клавиатуры запущена. Раскладки: RU={TextSender.DescribeLayout(_ruHkl)}, EN={TextSender.DescribeLayout(_enHkl)}");
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        _listener.KeyEvent -= OnKeyEvent;
        _listener.Stop();
        Log?.Invoke("Служба клавиатуры остановлена.");
    }

    private void DiscoverLayouts()
    {
        var list = new IntPtr[64];
        var count = NativeMethods.GetKeyboardLayoutList(list.Length, list);

        for (var i = 0; i < count; i++)
        {
            var lang = (ushort)(list[i].ToInt64() & 0xFFFF);
            switch (lang)
            {
                case NativeMethods.LANG_RUSSIAN:
                    _ruHkl = list[i];
                    break;
                case NativeMethods.LANG_ENGLISH_US:
                    _enHkl = list[i];
                    break;
            }
        }

        // Если нужной раскладки нет в системе — пробуем загрузить.
        if (_ruHkl == IntPtr.Zero)
            _ruHkl = NativeMethods.LoadKeyboardLayout(NativeMethods.KlidRussian, NativeMethods.KLF_ACTIVATE);

        if (_enHkl == IntPtr.Zero)
            _enHkl = NativeMethods.LoadKeyboardLayout(NativeMethods.KlidEnglishUs, NativeMethods.KLF_ACTIVATE);
    }

    private void InitializeKeyState()
    {
        if ((NativeMethods.GetKeyState((int)NativeMethods.VK_CAPITAL) & 1) != 0)
            _keyState[NativeMethods.VK_CAPITAL] |= 0x01;
    }

    private bool OnKeyEvent(RawKeyEventArgs e)
    {
        if (TestMode)
            Log?.Invoke($"[test] vk=0x{e.VkCode:X2} down={e.IsDown}");

        if (!e.IsDown)
            return OnKeyUp(e);

        UpdateKeyState(e.VkCode, down: true);

        if (HandleHotkeys(e))
            return true;

        if (IsAnyModifierHeld())
        {
            _word.Clear();
            return false;
        }

        var foreground = _foregroundWindow();
        if (foreground != _lastForeground)
        {
            _lastForeground = foreground;
            _word.Clear();
            _line.Clear();
            _foregroundExcluded = IsOwnOrExcludedProcess(foreground);
        }

        if (_foregroundExcluded)
            return false;

        // В поле пароля ничего не накапливаем и не конвертируем.
        if (_passwordDetector.IsPasswordFieldFocused())
        {
            _word.Clear();
            _line.Clear();
            return false;
        }

        if (IsNavigationKey(e.VkCode))
        {
            _word.Clear();
            if (e.VkCode is NativeMethods.VK_ESCAPE or NativeMethods.VK_LEFT
                or NativeMethods.VK_RIGHT or NativeMethods.VK_HOME or NativeMethods.VK_END)
            {
                _line.Clear();
            }
            return false;
        }

        if (e.VkCode == NativeMethods.VK_BACK)
        {
            if (_word.Length > 0) _word.Length--;
            if (_line.Length > 0) _line.Length--;
            return false;
        }

        var ch = _charReader(e.VkCode, e.ScanCode);
        if (ch is null)
            return false;

        var c = ch.Value;

        // Буква и знак, который на другой раскладке был бы буквой, — это ещё слово.
        // «rj,ehf» человек набирает как одно слово, и запятая здесь — буква «б»,
        // а не конец слова. Знак печатается сразу: ждать пробела он не должен.
        if (LayoutConverter.IsTokenChar(c))
        {
            if (_word.Length < MaxWordBuffer)
                _word.Append(c);

            AppendLine(c);
            return false;
        }

        // Настоящий разделитель — пробел, Enter, Tab, цифра, «!». Здесь и решаем.
        // Буфер, упёршийся в предел, описывает слово не целиком — такое не трогаем.
        var converted = false;
        if (Enabled && AutoConvert && _word.Length >= 1 && _word.Length < MaxWordBuffer)
            converted = TryAutoConvert(c);

        _word.Clear();

        if (converted)
        {
            // Клавишу-разделитель мы ввели сами, исходное нажатие гасим.
            _suppressKeyUpVk = e.VkCode;
            return true;
        }

        AppendLine(c);
        return false;
    }

    private bool OnKeyUp(RawKeyEventArgs e)
    {
        UpdateKeyState(e.VkCode, down: false);

        if (_suppressKeyUpVk != 0 && e.VkCode == _suppressKeyUpVk)
        {
            _suppressKeyUpVk = 0;
            return true;
        }

        return false;
    }

    private bool HandleHotkeys(RawKeyEventArgs e)
    {
        if (KeyBindings.Count == 0) return false;

        var shift = IsDown(NativeMethods.VK_SHIFT);
        var alt = IsDown(NativeMethods.VK_MENU);
        var ctrl = IsDown(NativeMethods.VK_CONTROL);
        var win = IsDown(NativeMethods.VK_LWIN) || IsDown(NativeMethods.VK_RWIN);

        foreach (var binding in KeyBindings)
        {
            if (!Hotkeys.Matches(binding, e.VkCode, shift, alt, ctrl, win)) continue;

            switch (binding.Action)
            {
                case HotkeyAction.FixLastWord:
                    FixLastWord();
                    break;

                case HotkeyAction.ConvertSelection:
                    ConvertSelection();
                    break;

                case HotkeyAction.ToggleCase:
                    ToggleCaseLastWord();
                    break;

                case HotkeyAction.Transliterate:
                    TransliterateLastWord();
                    break;

                default:
                    return false;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Shift+Pause: перевести выделенное в активном приложении. Работа уходит на свою нить,
    /// поэтому здесь только проверки и запуск — слушатель должен отвечать мгновенно.
    /// </summary>
    private void ConvertSelection()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return;

        // Shift+Pause — прямая команда «переведи выделенное», а не догадка. Проверки
        // исключённых программ и полей пароля остаются у автопереключения: здесь человек
        // уже сказал, что именно надо сделать, и ответ должен быть однозначным.
        // После замены выделенного буфер строки уже не описывает то, что на экране.
        _word.Clear();
        _line.Clear();

        SelectionConverter.BeginConvert(_ruHkl, _enHkl, message => Log?.Invoke(message));
    }

    private bool TryAutoConvert(char delimiter)
    {
        var token = _word.ToString();
        if (token.Length == 0) return false;

        // Хвостовые знаки — пунктуация, а не буква чужой раскладки: «ghbdtn,» — это
        // «привет,». Внутри слова знак — наоборот, буква: «rj,ehf» → «кобура».
        LayoutConverter.SplitTrailingPunctuation(token, out var core, out var suffix);
        if (core.Length == 0) return false;

        // Исключение проверяем и на слове с пунктуацией, и на его буквенной части:
        // в списке могло оказаться и «ghbdtn», и «ghbdtn,».
        if (_exceptions.IsExcluded(core) ||
            (suffix.Length > 0 && _exceptions.IsExcluded(token)))
        {
            Log?.Invoke($"Исключение: «{token}» — не переключаю.");
            return false;
        }

        // Принудительная замена сильнее эвристики: человек уже сказал, что здесь печатать.
        if (_forced.TryApply(core, out var forcedTarget))
        {
            var forcedLayout = LayoutConverter.IsCyrillicWord(forcedTarget) ? _ruHkl : _enHkl;
            var replaced = forcedTarget + suffix;

            if (!ReplaceTyped(token, replaced, forcedLayout, delimiter, forced: true)) return false;

            Log?.Invoke($"Принудительно: «{token}» → «{replaced}»");
            return true;
        }

        // Решение принимает модель языка: «насколько это похоже на свою раскладку»
        // против «насколько перевод похож на чужую». Оценки пишем в журнал — по ним
        // видно, почему слово осталось как есть, если человек ждёт обратного.
        var decision = ConversionDecision.Evaluate(token);
        if (!decision.Convert)
            return false;

        var toRussian = decision.Direction == ConversionDirection.ToRussian;
        var target = toRussian ? _ruHkl : _enHkl;
        if (!ReplaceTyped(token, decision.Converted, target, delimiter, forced: false)) return false;

        Log?.Invoke($"Авто: «{token}» → «{decision.Converted}» ({decision.Describe()})");
        return true;
    }

    /// <summary>
    /// Стереть набранное, переключить раскладку, напечатать исправленное и разделитель.
    /// Буфер строки обновляется здесь же, чтобы Pause работал с тем, что видно на экране.
    /// </summary>
    private bool ReplaceTyped(string typed, string converted, IntPtr target, char delimiter, bool forced)
    {
        if (target == IntPtr.Zero) return false;

        _output.SendBackspaces(typed.Length);
        _output.SwitchLayout(target);
        SwitchSound.Play();
        _output.SendText(converted);
        SendDelimiter(delimiter);

        if (_line.Length >= typed.Length)
            _line.Length -= typed.Length;
        _line.Append(converted);
        _line.Append(delimiter);

        if (forced)
        {
            // Принудительную замену не «отменяют» клавишей Pause: она задана руками,
            // поэтому обучение по отменам здесь не включаем.
            _exceptions.ForgetAutoConversion();
        }
        else
        {
            // Запоминаем пару «что набрали → что напечатали»: если человек тут же нажмёт Pause,
            // это будет отмена нашей правки, и повторные отмены избавят его от такой же правки впредь.
            // Сравнивать надо без хвостовой пунктуации: на экране остаётся «привет,»,
            // а Pause вернёт именно слово «привет» и запрос «ghbdtn».
            LayoutConverter.SplitTrailingPunctuation(typed, out var typedCore, out _);
            LayoutConverter.SplitTrailingPunctuation(converted, out var convertedCore, out _);
            _exceptions.NoteAutoConversion(typedCore, convertedCore);
        }

        return true;
    }

    private void FixLastWord()
    {
        // После ручной правки буфер слова уже не описывает то, что на экране:
        // без сброса следующее набранное слово проверялось бы вместе с предыдущим.
        _word.Clear();

        var (start, coreEnd, rest) = FindLastToken();
        if (coreEnd <= start) return;

        var word = _line.ToString(start, coreEnd - start);
        if (word.Length == 0 || !LayoutConverter.IsLetter(word[0])) return;

        IntPtr target;
        string convertedCore;
        var forced = false;

        if (_forced.TryApply(word, out var forcedTarget))
        {
            forced = true;
            convertedCore = forcedTarget;
            target = LayoutConverter.IsCyrillicWord(forcedTarget) ? _ruHkl : _enHkl;
        }
        else if (LayoutConverter.IsLatinToken(word))
        {
            convertedCore = LayoutConverter.ToRussian(word);
            target = _ruHkl;
        }
        else if (LayoutConverter.IsCyrillicToken(word))
        {
            convertedCore = LayoutConverter.ToEnglish(word);
            target = _enHkl;
        }
        else
        {
            return;
        }

        if (target == IntPtr.Zero) return;

        var converted = convertedCore + rest;

        var deleteCount = _line.Length - start;
        _output.SendBackspaces(deleteCount);
        _output.SwitchLayout(target);
        SwitchSound.Play();
        _output.SendText(converted);

        _line.Remove(start, _line.Length - start);
        _line.Append(converted);

        Log?.Invoke(forced
            ? $"Принудительно: «{word}» → «{converted}»"
            : $"Вручную: «{word}» → «{converted}»");

        // Пара «что набрали — что получилось» уходит в окно быстрого добавления:
        // человек уже показал, как надо, и это можно запомнить одним нажатием.
        NotifyManualFix(new ManualFix(word, converted, target == _ruHkl, DateTime.Now));

        if (forced)
        {
            _exceptions.ForgetAutoConversion();
            return;
        }

        // Если это отмена только что сделанной автоправки — считаем. Второй раз подряд —
        // слово уходит в исключения, чтобы программа не спорила с человеком дважды.
        // Сравниваем без хвоста: автоправка помнит слово, а не пробел после него.
        var feedback = _exceptions.NoteManualConversion(word, convertedCore);
        if (feedback.Learned)
        {
            Log?.Invoke($"Запомнил: «{feedback.Word}» больше не переключаю (правку отменяли {feedback.RevertCount} раза).");
            ExceptionsChanged?.Invoke();
        }
        else if (feedback.RevertCount > 0)
        {
            Log?.Invoke($"Отмена автоправки: «{word}» → «{convertedCore}» ({feedback.RevertCount} из {ExceptionBook.LearnThreshold}).");
        }
    }

    private void ToggleCaseLastWord()
    {
        _word.Clear();

        var (start, coreEnd, rest) = FindLastToken();
        if (coreEnd <= start) return;

        var word = _line.ToString(start, coreEnd - start);
        if (word.Length == 0) return;

        var toggled = ToggleCase(word);
        if (toggled == word) return;

        var replaced = toggled + rest;

        var deleteCount = _line.Length - start;
        _output.SendBackspaces(deleteCount);
        _output.SendText(replaced);

        _line.Remove(start, _line.Length - start);
        _line.Append(replaced);

        Log?.Invoke($"Регистр: «{word}» → «{toggled}»");
    }

    private void TransliterateLastWord()
    {
        _word.Clear();

        var (start, coreEnd, rest) = FindLastToken();
        if (coreEnd <= start) return;

        var word = _line.ToString(start, coreEnd - start);
        if (word.Length == 0) return;

        // Кириллицу читаем по-русски, латиницу — наоборот, в кириллицу: тогда
        // «ghbdtn» и «привет» дают один и тот же результат.
        var translit = LayoutConverter.IsCyrillicToken(word)
            ? LayoutConverter.Transliterate(word)
            : LayoutConverter.ToRussian(word);

        if (translit == word) return;

        var replaced = translit + rest;

        var deleteCount = _line.Length - start;
        _output.SendBackspaces(deleteCount);
        _output.SendText(replaced);

        _line.Remove(start, _line.Length - start);
        _line.Append(replaced);

        Log?.Invoke($"Транслит: «{word}» → «{translit}»");
    }

    /// <summary>
    /// Последнее слово в буфере строки: буквы и знаки внутри него, без хвостовой пунктуации.
    /// Возвращает границы слова и хвост после него (пунктуация, пробелы), который надо
    /// напечатать обратно как есть: «ghbdtn,» — это слово «ghbdtn» и хвост «,».
    /// </summary>
    private (int start, int coreEnd, string rest) FindLastToken()
    {
        var s = _line.ToString();
        var end = s.Length;

        // Хвост после слова: пробелы, «!», тире — всё, что словом не является.
        while (end > 0 && !LayoutConverter.IsTokenChar(s[end - 1]))
            end--;

        // Последние знаки внутри слова — пунктуация, а не буква чужой раскладки.
        var coreEnd = end;
        while (coreEnd > 0 && LayoutConverter.IsTokenPunctuation(s[coreEnd - 1]))
            coreEnd--;

        var start = coreEnd;
        while (start > 0 && LayoutConverter.IsTokenChar(s[start - 1]))
            start--;

        return (start, coreEnd, s[coreEnd..]);
    }

    private static string ToggleCase(string word)
    {
        var hasUpper = word.Any(char.IsUpper);
        return hasUpper ? word.ToLowerInvariant() : word.ToUpperInvariant();
    }

    private static bool IsNavigationKey(uint vk) => vk is
        NativeMethods.VK_LEFT or NativeMethods.VK_RIGHT or NativeMethods.VK_UP or NativeMethods.VK_DOWN
        or NativeMethods.VK_HOME or NativeMethods.VK_END or NativeMethods.VK_DELETE
        or NativeMethods.VK_INSERT or NativeMethods.VK_ESCAPE
        or NativeMethods.VK_PRIOR or NativeMethods.VK_NEXT;

    private void UpdateKeyState(uint vk, bool down)
    {
        switch (vk)
        {
            case NativeMethods.VK_SHIFT or NativeMethods.VK_LSHIFT:
                SetKey(NativeMethods.VK_SHIFT, down);
                SetKey(NativeMethods.VK_LSHIFT, down);
                break;
            case NativeMethods.VK_RSHIFT:
                SetKey(NativeMethods.VK_SHIFT, down);
                SetKey(NativeMethods.VK_RSHIFT, down);
                break;
            case NativeMethods.VK_CONTROL or NativeMethods.VK_LCONTROL:
                SetKey(NativeMethods.VK_CONTROL, down);
                SetKey(NativeMethods.VK_LCONTROL, down);
                break;
            case NativeMethods.VK_RCONTROL:
                SetKey(NativeMethods.VK_CONTROL, down);
                SetKey(NativeMethods.VK_RCONTROL, down);
                break;
            case NativeMethods.VK_MENU or NativeMethods.VK_LMENU:
                SetKey(NativeMethods.VK_MENU, down);
                SetKey(NativeMethods.VK_LMENU, down);
                break;
            case NativeMethods.VK_RMENU:
                SetKey(NativeMethods.VK_MENU, down);
                SetKey(NativeMethods.VK_RMENU, down);
                break;
            case NativeMethods.VK_LWIN:
                SetKey(NativeMethods.VK_LWIN, down);
                break;
            case NativeMethods.VK_RWIN:
                SetKey(NativeMethods.VK_RWIN, down);
                break;
            case NativeMethods.VK_CAPITAL:
                if (down) _keyState[NativeMethods.VK_CAPITAL] ^= 0x01;
                break;
        }
    }

    private void SetKey(uint vk, bool down) => _keyState[vk] = down ? (byte)0x80 : (byte)0;

    private bool IsDown(uint vk) => (_keyState[vk] & 0x80) != 0;

    private bool IsAnyModifierHeld() =>
        IsDown(NativeMethods.VK_CONTROL) || IsDown(NativeMethods.VK_MENU)
        || IsDown(NativeMethods.VK_LWIN) || IsDown(NativeMethods.VK_RWIN);

    private char? ToChar(uint vk, uint scan)
    {
        var layout = GetForegroundLayout();
        var sb = new StringBuilder(8);
        var ret = NativeMethods.ToUnicodeEx(vk, scan, _keyState, sb, sb.Capacity, 0, layout);
        if (ret > 0 && sb.Length > 0)
            return sb[0];
        return null;
    }

    private static IntPtr GetForegroundLayout()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return NativeMethods.GetKeyboardLayout(0);

        var tid = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        return NativeMethods.GetKeyboardLayout(tid);
    }

    private bool IsOwnOrExcludedProcess(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _ownProcessId) return true;

        if (_excludedProcesses.Count == 0) return false;

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return _excludedProcesses.Contains(process.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    private void AppendLine(char c)
    {
        _line.Append(c);
        if (_line.Length > MaxLineBuffer)
            _line.Remove(0, _line.Length - MaxLineBuffer);
    }

    /// <summary>
    /// Запомнить ручное исправление и сказать об этом окну. Храним только последние
    /// несколько: это не история, а материал для окна «добавить быстро».
    /// </summary>
    private void NotifyManualFix(ManualFix fix)
    {
        if (fix.Typed.Length == 0 || fix.Fixed.Length == 0) return;
        if (string.Equals(fix.Typed, fix.Fixed, StringComparison.Ordinal)) return;

        _recentFixes.Enqueue(fix);
        while (_recentFixes.Count > 12)
            _recentFixes.Dequeue();

        ManualFixMade?.Invoke(fix);
    }

    private void SendDelimiter(char c)
    {
        switch (c)
        {
            case '\r':
            case '\n':
                _output.SendVirtualKey(NativeMethods.VK_RETURN);
                break;
            case '\t':
                _output.SendVirtualKey(NativeMethods.VK_TAB);
                break;
            default:
                _output.SendText(c.ToString());
                break;
        }
    }

    public void Dispose()
    {
        Stop();
        _listener.Dispose();
        _passwordDetector.Dispose();
    }
}
