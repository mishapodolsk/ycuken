using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TypeProbe;

/// <summary>
/// Сквозная проверка «как у пользователя»: окно с полем ввода, рядом настоящий Йцукен,
/// набор слова латиницей по физическим клавишам. Проверяет то, что не проверить юнит-тестами:
///   1) слушатель Йцукена получает нажатия;
///   2) автопереключение исправляет уже набранное слово;
///   3) раскладка активного окна действительно меняется, а не только текст;
///   4) принудительная замена из настроек срабатывает даже на одной букве;
///   5) Shift+Pause переводит выделенное в другом окне;
///   6) слово из исключений не трогается, а повторно отменённая автоправка запоминается.
///
/// Йцукен запускается с YCUKEN_TEST_INPUT=1 — иначе он честно игнорирует эмулированный ввод.
/// Настройки теста живут в отдельном каталоге (YCUKEN_CONFIG_DIR), настоящие не трогаются.
/// Отчёт пишется в UTF-8-файл %TEMP%\typeprobe-report.txt и дублируется в stdout.
/// </summary>
internal static class Program
{
    private static TextBox _input = null!;
    private static Form _form = null!;
    private static readonly List<string> Failures = new();
    private static int _keysSeen;
    private static int _formKeys;
    private static string _configDir = string.Empty;
    private static bool _withApp;

    [STAThread]
    private static int Main(string[] args)
    {
        // При перенаправлении stdout консольная кодировка портит русский текст,
        // поэтому отчёт всегда пишем в UTF-8-файл.
        var report = CreateReportFile();
        Console.SetOut(new StreamWriter(report, append: false, Encoding.UTF8) { AutoFlush = true });

        var noApp = args.Contains("--no-app");
        _withApp = !noApp;
        var pathArg = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        var appPath = Path.GetFullPath(pathArg ?? @"..\..\..\Ycuken\bin\Debug\net8.0-windows\Ycuken.exe");

        if (!noApp && !File.Exists(appPath))
        {
            Console.WriteLine($"НЕТ ФАЙЛА: {appPath}");
            return 2;
        }

        var logDir = NewTempDir("typeprobe-log-");

        // Свои настройки: слово-исключение, чтобы проверить, что его не трогают,
        // и принудительная замена, которая обязана срабатывать даже на одной букве.
        _configDir = NewTempDir("typeprobe-config-");
        File.WriteAllText(
            Path.Combine(_configDir, "settings.json"),
            "{ \"AutoConvert\": true, \"TrayHintShownOnce\": true, " +
            "\"ExcludedProcesses\": [], \"ExcludedWords\": [\"ntcn\"], " +
            "\"ForcedWords\": [ { \"Typed\": \"z\", \"Target\": \"я\" } ] }");

        _form = new Form
        {
            Text = "TypeProbe",
            Width = 520,
            Height = 220,
            StartPosition = FormStartPosition.CenterScreen,
        };

        _input = new TextBox
        {
            Dock = DockStyle.Top,
            Font = new Font("Segoe UI", 14),
            Multiline = true,
            Height = 120,
        };
        _form.Controls.Add(_input);
        _form.KeyPreview = true;
        _form.KeyDown += (_, _) => _formKeys++;

        _input.KeyDown += (_, _) => _keysSeen++;
        _input.KeyUp += (_, _) => _keysSeen++;

        // Страховка от зависания: без неё окно остаётся на экране и запуск теста
        // выглядит как «сломалось» — ровно то, что случилось при отладке самого теста.
        var watchdog = new System.Windows.Forms.Timer { Interval = 150_000 };
        watchdog.Tick += (_, _) =>
        {
            Console.WriteLine("ТАЙМАУТ: сценарий не завершился за 150 секунд.");
            Fail("сценарий не завершился за 150 секунд");
            watchdog.Stop();
            _form.Close();
        };
        watchdog.Start();

        _form.Shown += (_, _) =>
        {
            _input.Focus();
            try
            {
                RunScenario(noApp, appPath, logDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine("ИСКЛЮЧЕНИЕ: " + ex);
                Fail("сценарий упал: " + ex.Message);
            }
            finally
            {
                watchdog.Stop();
                _form.Close();
            }
        };

        Application.Run(_form);

        // Провалы вне попыток (таймаут, падение сценария) тоже должны попасть в отчёт.
        Failures.AddRange(AttemptFailures);

        Console.WriteLine();
        if (Failures.Count == 0)
        {
            Console.WriteLine("ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ");
            return 0;
        }

        foreach (var failure in Failures) Console.WriteLine("ПРОВАЛ: " + failure);
        return 1;
    }

    /// <summary>
    /// Файл отчёта. В ограниченной среде (песочница, права) %TEMP% может быть недоступен
    /// на запись — тогда пишем рядом с тестом: отчёт не должен падать сам.
    /// </summary>
    private static string CreateReportFile()
    {
        foreach (var root in new[] { Path.GetTempPath(), AppContext.BaseDirectory })
        {
            try
            {
                var path = Path.Combine(root, "typeprobe-report.txt");
                File.WriteAllText(path, string.Empty);
                return path;
            }
            catch
            {
                // Пробуем следующий каталог.
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "typeprobe-report.txt");
    }

    private static string NewTempDir(string prefix)
    {
        var name = prefix + Guid.NewGuid().ToString("N")[..8];

        foreach (var root in new[] { Path.GetTempPath(), AppContext.BaseDirectory })
        {
            try
            {
                var dir = Path.Combine(root, name);
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch
            {
                // Каталог недоступен — пробуем следующий.
            }
        }

        throw new InvalidOperationException("нет каталога, куда можно писать временные файлы");
    }

    private static void RunScenario(bool noApp, string appPath, string logDir)
    {
        Process? appProcess = null;

        if (!noApp)
        {
            appProcess = new Process
            {
                StartInfo = new ProcessStartInfo(appPath)
                {
                    UseShellExecute = false,
                    Environment =
                    {
                        ["YCUKEN_LOG_DIR"] = logDir,
                        ["YCUKEN_CONFIG_DIR"] = _configDir,
                        ["YCUKEN_TEST_INPUT"] = "1",
                    },
                },
            };
            appProcess.Start();
        }

        try
        {
            // Даём движку встать на ноги и отобрать у нас фокус — потом забираем обратно.
            Thread.Sleep(3500);

            // Фокус может перехватить человек за этой же машиной или другая программа
            // (проверено: во время прогона прилетал настоящий Ctrl, а окно интерфейса
            // забирало фокус себе). Такой прогон недостоверен, поэтому повторяем его целиком.
            for (var attempt = 1; attempt <= 6; attempt++)
            {
                Console.WriteLine($"--- попытка {attempt} ---");
                AttemptFailures.Clear();

                if (TryScenarios() && AttemptFailures.Count == 0)
                {
                    // Главная жалоба на программу — «вылетает из трея». После всей этой
                    // работы она обязана быть жива: если процесс пропал, тест это скажет.
                    if (appProcess is not null && appProcess.HasExited)
                        Failures.Add($"программа Йцукен завершилась сама: код {appProcess.ExitCode}");
                    else if (appProcess is not null)
                        Console.WriteLine("PASS  программа Йцукен жива после всех сценариев");

                    return;
                }

                Thread.Sleep(1200);
            }

            Failures.AddRange(AttemptFailures.Distinct());
            AttemptFailures.Clear();
            Failures.Add("прогон не удалось довести за 6 попыток: фокус постоянно перехватывают");
        }
        finally
        {
            try { appProcess?.Kill(); } catch { }
            appProcess?.Dispose();
        }

        Thread.Sleep(200);
        var log = Path.Combine(logDir, "app.log");
        Console.WriteLine("--- лог Йцукена ---");
        Console.WriteLine(File.Exists(log) ? File.ReadAllText(log) : "(нет лога)");
        Console.WriteLine("--- лог окончен ---");
    }

    /// <summary>Проверки текущей попытки: в отчёт они попадают, только если все попытки неудачны.</summary>
    private static readonly List<string> AttemptFailures = new();

    /// <summary>Один прогон сценариев подряд. false — попытку надо повторить.</summary>
    private static bool TryScenarios()
    {
        _keysSeen = 0;
        _formKeys = 0;

        return TryScenarioAutoConvert()
               && TryScenarioWordWithComma()
               && TryScenarioPause()
               && TryScenarioForced()
               && TryScenarioSelection()
               && TryScenarioExceptions();
    }

    /// <summary>Сценарий 1: раскладка EN, набираем «привет» латиницей.</summary>
    private static bool TryScenarioAutoConvert()
    {
        if (!PrepareInput()) return false;

        ForceEnglishLayout();
        Thread.Sleep(150);

        TypeWord("ghbdtn");

        // Йцукен живёт в своём процессе: его backspace и текст приходят в нашу
        // очередь сообщений, и без прокачки окно их просто не увидит.
        Pump(1200);

        if (!FocusHeld()) return false;

        var typed = _input.Text;
        var hkl = CurrentThreadLayout();
        Console.WriteLine($"В поле: «{typed}» (клавиш {_keysSeen}), раскладка {Describe(hkl)}");

        var fixedUp = typed.Trim() == "привет";
        var delimiter = typed.EndsWith(' ');
        var switched = LayoutOf(hkl) == 0x0419;

        Check(fixedUp, "слово исправлено на «привет»", $"в поле «{typed}»");
        Check(delimiter, "разделитель доставлен один раз", "");
        Check(switched, "раскладка переключилась на RU", $"осталась {Describe(hkl)}");

        return fixedUp && delimiter && switched;
    }

    /// <summary>
    /// Сценарий 1б: слово со знаком. На английской раскладке набрано «rj,ehf» —
    /// это «кобура»: запятая внутри слова является буквой «б», а не разделителем.
    /// Именно этот случай не работал: слово рвалось на «rj» и «ehf».
    /// </summary>
    private static bool TryScenarioWordWithComma()
    {
        if (!PrepareInput()) return false;

        ForceEnglishLayout();
        Thread.Sleep(150);

        TypeLetters("rj,ehf");
        Pump(300);
        TapKey(0x20); // пробел
        Pump(1200);

        if (!FocusHeld()) return false;

        var typed = _input.Text;
        var hkl = CurrentThreadLayout();
        Console.WriteLine($"Слово с запятой: в поле «{typed}», раскладка {Describe(hkl)}");

        var fixedUp = typed.Trim() == "кобура";
        var switched = LayoutOf(hkl) == 0x0419;

        Check(fixedUp, "слово со знаком исправлено на «кобура»", $"в поле «{typed}»");
        Check(switched, "слово со знаком переключило раскладку на RU", $"осталась {Describe(hkl)}");

        return fixedUp && switched;
    }

    /// <summary>Сценарий 2: на русской раскладке набрали «hello» и нажали Pause.</summary>
    private static bool TryScenarioPause()
    {
        if (!PrepareInput()) return false;

        ForceRussianLayout();
        Thread.Sleep(150);

        // Без пробела: с разделителем автопереключение исправило бы слово само,
        // и горячая клавиша осталась бы непроверенной.
        TypeLetters("hello");
        Pump(600);
        Console.WriteLine($"После набора: «{_input.Text}», раскладка {Describe(CurrentThreadLayout())}");

        TapKey(0x13); // Pause
        Pump(900);

        if (!FocusHeld()) return false;

        var afterPause = _input.Text;
        var hklAfterPause = CurrentThreadLayout();
        Console.WriteLine($"После Pause: «{afterPause}», раскладка {Describe(hklAfterPause)}");

        var fixedUp = afterPause.TrimEnd().EndsWith("hello", StringComparison.Ordinal);
        var switched = LayoutOf(hklAfterPause) == 0x0409;

        Check(fixedUp, "Pause исправил слово на «hello»", $"в поле «{afterPause}»");
        Check(switched, "Pause переключил раскладку на EN", $"осталась {Describe(hklAfterPause)}");

        return fixedUp && switched;
    }

    /// <summary>
    /// Сценарий 3: принудительная замена из настроек. В настройках записано «z → я»,
    /// и это должно сработать на одной букве — обычная эвристика такое не трогает никогда.
    /// </summary>
    private static bool TryScenarioForced()
    {
        if (!_withApp) return true;

        if (!PrepareInput()) return false;

        ForceEnglishLayout();
        Thread.Sleep(150);

        TypeWord("z");
        Pump(1200);

        if (!FocusHeld()) return false;

        var text = _input.Text;
        var hkl = CurrentThreadLayout();
        Console.WriteLine($"Принудительно: в поле «{text}», раскладка {Describe(hkl)}");

        var replaced = text.Trim() == "я";
        var switched = LayoutOf(hkl) == 0x0419;

        Check(replaced, "принудительная замена «z» → «я»", $"в поле «{text}»");
        Check(switched, "принудительная замена переключила раскладку на RU", $"осталась {Describe(hkl)}");

        return replaced && switched;
    }

    /// <summary>
    /// Сценарий 4: Shift+Pause переводит <b>выделенный</b> текст в чужом окне —
    /// здесь в этом самом поле. Выделение читается без буфера обмена, если приложение
    /// отдаёт его через UI Automation, и через Ctrl+C, если нет.
    /// </summary>
    private static bool TryScenarioSelection()
    {
        if (!PrepareInput()) return false;

        _input.Text = "ghbdtn";
        _input.SelectAll();

        if (!RequireFocus()) return false;

        // Shift держим нажатым: иначе движок увидит обычный Pause.
        HoldKey(0x10, down: true);
        TapKey(0x13); // Pause
        HoldKey(0x10, down: false);

        // Перевод идёт на своей нити: UI Automation и буфер обмена медленные.
        Pump(2500);

        var text = _input.Text;
        var hkl = CurrentThreadLayout();
        Console.WriteLine($"Выделенное: в поле «{text}», раскладка {Describe(hkl)}");

        var converted = text.Trim() == "привет";
        var switched = LayoutOf(hkl) == 0x0419;

        // Фокус мог уехать уже после перевода (окно за спиной никто не держит).
        // Тогда смотрим на результат: если текст правильный — проверка состоялась,
        // если нет — считаем попытку недостоверной и повторяем.
        if (!converted && !FocusHeld()) return false;

        Check(converted, "Shift+Pause перевёл выделенное на русский", $"в поле «{text}»");
        Check(switched, "Shift+Pause переключил раскладку на RU", $"осталась {Describe(hkl)}");

        return converted && switched;
    }

    /// <summary>
    /// Сценарий 5: слова-исключения и обучение на отменах. Проверяем на живой программе
    /// и на её файле настроек — так видно, что список не только помнится, но и сохраняется.
    /// </summary>
    private static bool TryScenarioExceptions()
    {
        if (!_withApp) return true;

        // 3a. Слово записано в настройках как исключение — его не переключают.
        if (!PrepareInput()) return false;

        ForceEnglishLayout();
        Thread.Sleep(150);
        TypeWord("ntcn");
        Pump(1200);

        // Фокус мог уехать уже после набора: решает текст в поле, а не то, кто сейчас сверху.
        var text = _input.Text;
        Console.WriteLine($"Исключение: в поле «{text}»");
        var untouched = text.Trim() == "ntcn";
        Check(untouched, "исключение: слово из списка не переключается", $"в поле «{text}»");

        if (!untouched) return false;

        // 3b. Отменяем автоправку, пока слово не выучится (порог — две отмены подряд).
        var settingsPath = Path.Combine(_configDir, "settings.json");
        for (var cycle = 1; cycle <= 3 && !SettingsContains(settingsPath, "ntvf"); cycle++)
        {
            if (!PrepareInput()) return false;

            TypeWord("ntvf");
            Pump(1200);

            if (_input.Text.Trim() == "ntvf")
            {
                // Либо слово уже выучено прошлой попыткой, либо автоправка не сработала.
                if (SettingsContains(settingsPath, "ntvf")) break;

                Console.WriteLine("автоправка «ntvf» не сработала — повторим попытку");
                return false;
            }

            TapKey(0x13); // Pause — отменяем правку
            Pump(1000);

            Console.WriteLine($"Отмена №{cycle}: «{_input.Text}»");

            if (!_input.Text.Trim().EndsWith("ntvf", StringComparison.Ordinal))
            {
                Console.WriteLine("отмена не дошла до поля — фокус увели");
                return false;
            }
        }

        var saved = WaitForSetting(settingsPath, "ntvf", TimeSpan.FromSeconds(3));
        Check(saved, "выученное слово сохранено в настройках", "в settings.json его нет");

        if (!saved) return false;

        // 3c. И теперь движок его не трогает.
        if (!PrepareInput()) return false;

        TypeWord("ntvf");
        Pump(1200);

        var learnedQuiet = _input.Text.Trim() == "ntvf";
        Check(learnedQuiet, "выученное слово больше не переключается", $"в поле «{_input.Text}»");

        return learnedQuiet;
    }

    /// <summary>Чистое поле и гарантированный фокус. false — фокус у нас отобрали.</summary>
    private static bool PrepareInput()
    {
        _input.Clear();

        if (RequireFocus()) return true;

        Console.WriteLine($"окно проверки не стало активным ({DescribeForeground()})");
        return false;
    }

    private static bool RequireFocus()
    {
        _form.TopMost = true;
        ActivateSelf();
        return WaitForeground(TimeSpan.FromSeconds(1.5));
    }

    /// <summary>Фокус на месте? Если нет, результат недостоверен и попытку надо повторить.</summary>
    private static bool FocusHeld()
    {
        if (GetForegroundWindow() == _form.Handle) return true;

        Console.WriteLine($"фокус увели в сторону — прогон недостоверен ({DescribeForeground()}), " +
                          $"в поле «{_input.Text}», раскладка {Describe(CurrentThreadLayout())}");
        return false;
    }

    private static bool SettingsContains(string path, string word)
    {
        try
        {
            return File.Exists(path)
                   && File.ReadAllText(path).Contains($"\"{word}\"", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            // Файл настроек перезаписывается прямо сейчас — прочитаем ещё раз.
            return false;
        }
    }

    private static bool WaitForSetting(string path, string word, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (SettingsContains(path, word)) return true;
            Pump(100);
        }

        return SettingsContains(path, word);
    }

    private static void Check(bool condition, string name, string detail)
    {
        if (condition)
        {
            Pass(name);
            return;
        }

        Fail(detail.Length == 0 ? name : $"{name} ({detail})");
    }

    private static void Pass(string name) => Console.WriteLine("PASS  " + name);

    private static void Fail(string name)
    {
        Console.WriteLine("FAIL  " + name);
        AttemptFailures.Add(name);
    }

    /// <summary>Прокачивает очередь сообщений окна заданное время.</summary>
    private static void Pump(int milliseconds)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            Application.DoEvents();
            Thread.Sleep(25);
        }
    }

    private static void ActivateSelf()
    {
        _form.WindowState = FormWindowState.Normal;
        _form.Show();
        _form.BringToFront();

        var foreground = GetForegroundWindow();
        if (foreground != _form.Handle)
        {
            // Windows не даёт фоновому процессу забрать фокус у человека, который прямо
            // сейчас работает в другом окне. Одиночное нажатие Alt снимает эту блокировку:
            // система считает, что ввод только что был в нашем процессе.
            TapKey(0x12); // VK_MENU
            SetForegroundWindow(_form.Handle);

            foreground = GetForegroundWindow();
        }

        if (foreground != _form.Handle)
        {
            // Второй путь: без AttachThreadInput SetForegroundWindow молча ничего не делает.
            var foregroundThread = GetWindowThreadProcessId(foreground, out _);
            var ourThread = GetCurrentThreadId();
            var attached = foregroundThread != ourThread && AttachThreadInput(ourThread, foregroundThread, true);
            try
            {
                BringWindowToTop(_form.Handle);
                SetForegroundWindow(_form.Handle);
            }
            finally
            {
                if (attached) AttachThreadInput(ourThread, foregroundThread, false);
            }
        }

        if (GetForegroundWindow() != _form.Handle)
        {
            // Последний способ — тот же, что у Alt+Tab: он срабатывает там, где
            // SetForegroundWindow молча отказывает занятому человеком рабочему столу.
            SwitchToThisWindow(_form.Handle, true);
            Thread.Sleep(100);
        }

        _input.Focus();
    }

    private static void ForceEnglishLayout()
    {
        var hkl = LoadKeyboardLayout("00000409", 0x00000001);
        if (hkl == IntPtr.Zero)
        {
            Fail("не удалось загрузить/активировать EN");
            return;
        }

        ActivateKeyboardLayout(hkl, 0x00000001);
    }

    private static void ForceRussianLayout()
    {
        var hkl = LoadKeyboardLayout("00000419", 0x00000001);
        if (hkl == IntPtr.Zero)
        {
            Fail("не удалось загрузить/активировать RU");
            return;
        }

        ActivateKeyboardLayout(hkl, 0x00000001);
    }

    private static bool WaitForeground(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (GetForegroundWindow() == _form.Handle) return true;
            ActivateSelf();
            Thread.Sleep(100);
        }

        return GetForegroundWindow() == _form.Handle;
    }

    /// <summary>Печатает слово так, как его набрал бы человек на физической клавиатуре.</summary>
    private static void TypeWord(string word)
    {
        TypeLetters(word);
        TapKey(0x20); // пробел
    }

    private static void TypeLetters(string word)
    {
        foreach (var c in word)
            TapKey(VkOf(c));
    }

    /// <summary>Виртуальный код латинской буквы совпадает с её заглавной ASCII.</summary>
    private static ushort VkOf(char c)
    {
        // Запятая — та самая клавиша, из-за которой слово рвалось на два.
        if (c == ',') return 0xBC; // VK_OEM_COMMA

        var upper = char.ToUpperInvariant(c);
        if (upper is >= 'A' and <= 'Z') return upper;

        throw new ArgumentOutOfRangeException(nameof(c), c, "тест печатает только латинские буквы и запятую");
    }

    private static void TapKey(ushort vk)
    {
        var scan = (ushort)MapVirtualKey(vk, 0);
        var inputs = new[]
        {
            Key(vk, scan, up: false),
            Key(vk, scan, up: true),
        };

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length) Fail($"SendInput вернул {sent} из {inputs.Length}");
        Thread.Sleep(35);
    }

    /// <summary>Нажать и <b>не отпускать</b> (или отпустить) — нужно для Shift+Pause.</summary>
    private static void HoldKey(ushort vk, bool down)
    {
        var scan = (ushort)MapVirtualKey(vk, 0);
        var inputs = new[] { Key(vk, scan, up: !down) };

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length) Fail($"SendInput вернул {sent} из {inputs.Length}");
        Thread.Sleep(60);
    }

    private static INPUT Key(ushort vk, ushort scan, bool up) => new()
    {
        type = 1,
        U = new INPUTUNION
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = scan,
                dwFlags = up ? 0x0002u : 0u,
            },
        },
    };

    private static IntPtr CurrentThreadLayout() => GetKeyboardLayout(GetCurrentThreadId());

    /// <summary>Кто отобрал фокус — без этого «фокус увели» ни о чём не говорит.</summary>
    private static string DescribeForeground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return "нет активного окна";

        var title = new StringBuilder(256);
        GetWindowText(hwnd, title, title.Capacity);

        GetWindowThreadProcessId(hwnd, out var pid);
        var process = "?";
        try
        {
            process = Process.GetProcessById((int)pid).ProcessName;
        }
        catch
        {
            // Процесс мог закрыться.
        }

        return $"0x{hwnd.ToInt64():X} «{title}» ({process})";
    }

    private static ushort LayoutOf(IntPtr hkl) => (ushort)(hkl.ToInt64() & 0xFFFF);

    private static string Describe(IntPtr hkl)
    {
        var name = LayoutOf(hkl) switch
        {
            0x0419 => "RU",
            0x0409 => "EN",
            var other => $"0x{other:X4}",
        };
        return $"{name} (HKL 0x{hkl.ToInt64():X8})";
    }

    // ----- WinAPI -----

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    // Объединение размером с MOUSEINPUT (самый большой член), иначе INPUT = 32 байта
    // вместо 40 и SendInput возвращает ERROR_INVALID_PARAMETER.
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint idThread);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr ActivateKeyboardLayout(IntPtr hkl, uint flags);
}
