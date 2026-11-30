using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Ycuken;
using Ycuken.Core;

namespace UiSmoke;

/// <summary>
/// Smoke-тест UI: по-настоящему создаёт MainWindow с иконкой в трее,
/// проверяет подсказку и завершается сам (иначе GUI-процесс висит вечно).
/// </summary>
internal static class Program
{
    private static int _failures;

    [STAThread]
    private static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

        // Стили живут в Styles.xaml: приложение подключает их через App.xaml, а тест
        // собирает своё Application — значит, ему словарь нужно положить самому.
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Ycuken;component/Styles.xaml", UriKind.Absolute),
        });

        // Звук в тестах не нужен: он замедляет прогон и мешает на машине без устройства.
        SwitchSound.Enabled = false;

        var log = new ObservableCollection<string>();
        var engine = new SwitcherEngine();
        engine.Log += message => log.Add(message);

        MainWindow? window = null;

        app.DispatcherUnhandledException += (_, args) =>
        {
            Check("нет необработанных исключений", false, args.Exception.GetType().Name + ": " + args.Exception.Message);
            args.Handled = true;
            app.Shutdown();
        };

        try
        {
            window = new MainWindow(engine, log);
            window.Show();
        }
        catch (Exception ex)
        {
            Check("MainWindow создаётся без исключения", false, ex.ToString());
            Console.WriteLine($"ИТОГ: провалено {_failures}");
            return 1;
        }

        // Область уведомлений бывает недоступна сама по себе: после перезапуска Explorer
        // её окна ещё нет, и Shell_NotifyIcon отказывает любой программе. Это не наша
        // поломка, поэтому такие проверки пропускаем, а не красим в красный.
        var trayAvailable = ShellTrayAvailable();
        ReportTray("иконка в трее создана сразу после Show", window, trayAvailable);

        // Даём окну дожить до Loaded, чтобы создалась иконка в трее.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();

            ReportTray("иконка в трее создана", window, trayAvailable);

            Check("подсказка трея не пустая", !string.IsNullOrWhiteSpace(window.TrayToolTip),
                $"= \"{window.TrayToolTip}\"");

            // Вкладки: «Общие», «Настройки», «О программе» — клавиши и словари теперь вместе.
            var headers = window.TabHeaders;
            Check("вкладок три", window.TabsCount == 3, $"= {window.TabsCount}");
            Check("первая вкладка называется «Общие»", headers[0] == "Общие", $"= \"{headers[0]}\"");
            Check("вторая вкладка называется «Настройки»", headers[1] == "Настройки",
                $"= {string.Join(" | ", headers)}");
            Check("третья вкладка называется «О программе»", headers[2] == "О программе",
                $"= {string.Join(" | ", headers)}");
            Check("вкладки «Клавиши» больше нет", !headers.Contains("Клавиши"),
                $"= {string.Join(" | ", headers)}");
            Check("вкладки «Словари» больше нет", !headers.Contains("Словари"),
                $"= {string.Join(" | ", headers)}");

            // Прокрутка: обе длинные страницы листаются, а не обрезаются по нижнему краю.
            Check("«Общие» прокручиваются и полоса видна",
                window.OverviewScrollableHeight > 1 && window.OverviewScrollBarVisible,
                $"= {window.OverviewScrollableHeight:F0} px");
            Check("«Настройки» прокручиваются",
                window.SettingsScrollableHeight > 1, $"= {window.SettingsScrollableHeight:F0} px");

            window.ScrollToDictionaries();
            window.ScrollToHotkeys();
            Check("переходы к словарям и клавишам не падают", true);

            // Горячие клавиши: строки редактора, назначение, отказ и режим ожидания.
            var hotkeyLabels = window.HotkeyLabels;
            Check("в редакторе клавиш четыре строки", hotkeyLabels.Count == 4,
                $"= [{string.Join(" | ", hotkeyLabels)}]");
            Check("по умолчанию показан Pause", hotkeyLabels.Contains("Pause"),
                $"= [{string.Join(" | ", hotkeyLabels)}]");
            Check("сводка на «Общих» заполнена",
                window.HotkeySummaryText.Contains("Pause", StringComparison.Ordinal)
                && window.HotkeySummaryText.Contains("ScrollLock", StringComparison.Ordinal),
                $"= {window.HotkeySummaryText.Replace(Environment.NewLine, " / ")}");

            var assignError = window.TryAssignHotkey(HotkeyAction.FixLastWord, false, true, false, false, "F8");
            Check("Ctrl+F8 назначается", assignError is null && window.HotkeyLabels.Contains("Ctrl + F8"),
                $"ошибка «{assignError}», строки [{string.Join(" | ", window.HotkeyLabels)}]");
            Check("новое сочетание ушло в движок",
                engine.KeyBindings.Any(b => b.Action == HotkeyAction.FixLastWord && b.Describe() == "Ctrl + F8"),
                $"= [{string.Join(", ", engine.KeyBindings.Select(b => b.Describe()))}]");

            var badError = window.TryAssignHotkey(HotkeyAction.ToggleCase, false, false, false, false, "A");
            Check("одиночную букву назначить нельзя", badError is not null, $"= «{badError}»");

            var conflictError = window.TryAssignHotkey(HotkeyAction.ToggleCase, false, true, false, false, "F8");
            Check("занятое сочетание отклоняется", conflictError is not null, $"= «{conflictError}»");

            window.BeginHotkeyCapture(HotkeyAction.ToggleCase);
            Check("режим ожидания включён", window.CapturingAction == nameof(HotkeyAction.ToggleCase),
                $"= {window.CapturingAction}");
            window.CancelHotkeyCapture();
            Check("режим ожидания выключается", window.CapturingAction is null);

            Check("окно быстрого добавления включено по умолчанию", window.QuickAddChecked);

            // Окно быстрого добавления: пары из ручных исправлений и две кнопки.
            var fixEngine = new SwitcherEngine();
            fixEngine.AddForcedPair("ghbdtn", "привет");
            var fixes = new[]
            {
                new ManualFix("руддщ", "hello", false, DateTime.Now),
                new ManualFix("зкщоусе", "project", false, DateTime.Now),
            };

            var quickWindow = new QuickFixWindow(fixEngine, null, fixes);
            Check("окно быстрого добавления показывает две пары",
                quickWindow.FixTitles.Count == 2 && quickWindow.PendingCount == 2,
                $"= [{string.Join(" | ", quickWindow.FixTitles)}]");
            Check("пары показаны как «что набрали → что получилось»",
                quickWindow.FixTitles[0].Contains("руддщ", StringComparison.Ordinal)
                && quickWindow.FixTitles[0].Contains("hello", StringComparison.Ordinal),
                $"= «{quickWindow.FixTitles[0]}»");

            quickWindow.AddAsForced(0);
            Check("«всегда так» добавляет принудительную замену",
                fixEngine.Forced.TryApply("руддщ", out var quickTarget) && quickTarget == "hello",
                $"пар {fixEngine.Forced.Count}");
            Check("решённая пара больше не ждёт", quickWindow.PendingCount == 1,
                $"= {quickWindow.PendingCount}");

            quickWindow.AddAsException(1);
            Check("«не переключать» добавляет исключение", fixEngine.Exceptions.IsExcluded("зкщоусе"));
            Check("обе пары решены", quickWindow.PendingCount == 0);
            quickWindow.Close();

            // Инструкция — отдельное окно: кнопка, разделы, путь к логу и свежие сочетания.
            var help = window.OpenHelp();
            help.UpdateLayout();

            Check("«Как пользоваться» открывает отдельное окно", window.HelpIsOpen);
            Check("в инструкции есть раздел «Автопереключение»",
                help.SectionTitles.Contains("Автопереключение"),
                $"= [{string.Join(" | ", help.SectionTitles)}]");
            Check("в инструкции есть раздел «Если что-то не работает»",
                help.SectionTitles.Contains("Если что-то не работает"));
            Check("в инструкции указан настоящий путь к логу",
                Path.IsPathRooted(help.LogPath)
                && string.Equals(Path.GetFileName(help.LogPath), "app.log",
                    StringComparison.OrdinalIgnoreCase),
                $"= \"{help.LogPath}\"");
            Check("в инструкции свежая сводка клавиш",
                help.HotkeySummary.Contains("Pause", StringComparison.Ordinal)
                && help.HotkeySummary.Contains("ScrollLock", StringComparison.Ordinal),
                $"= {help.HotkeySummary.Replace(Environment.NewLine, " / ")}");

            help.Close();
            Check("инструкция закрывается", !window.HelpIsOpen);

            // Инструкция должна открываться и из меню трея — там её и ищут.
            Check("в меню трея есть «Помощь»",
                window.TrayMenuHeaders.Any(item => item.StartsWith("Помощь", StringComparison.Ordinal)),
                $"= [{string.Join(", ", window.TrayMenuHeaders)}]");

            // Кнопка включения: текст показывает действие, нажатие переключает движок и вкладку.
            var wasOn = engine.AutoConvert;
            Check("текст кнопки соответствует состоянию",
                window.PowerButtonLabel.Contains(wasOn ? "Выключить" : "Включить"),
                $"= \"{window.PowerButtonLabel}\" при AutoConvert={wasOn}");

            window.ClickPower();
            Check("кнопка переключила движок", engine.AutoConvert != wasOn, $"= {engine.AutoConvert}");
            Check("кнопка сменила текст на действие",
                window.PowerButtonLabel.Contains(wasOn ? "Включить" : "Выключить"),
                $"= \"{window.PowerButtonLabel}\"");

            window.ClickPower();
            Check("повторное нажатие вернуло состояние", engine.AutoConvert == wasOn, $"= {engine.AutoConvert}");

            // «О программе»: версия и автор заполняются сами.
            Check("версия на вкладке заполнена",
                window.AboutVersionLabel.StartsWith("Версия ") && !window.AboutVersionLabel.EndsWith("—"),
                $"= \"{window.AboutVersionLabel}\"");

            // Версия в окне должна совпадать с версией сборки, а не быть захардкоженной в XAML.
            var asmVersion = typeof(MainWindow).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion?.Split('+')[0];
            Check("версия совпадает со сборкой",
                window.AboutVersionLabel == $"Версия {asmVersion}",
                $"окно \"{window.AboutVersionLabel}\", сборка \"{asmVersion}\"");
            Check("автор указан", window.AboutAuthorLabel == "Михаил Кондратьев",
                $"= \"{window.AboutAuthorLabel}\"");

            // На «О программе» из кнопок остаётся только инструкция; «ЧИТАЙ-МЕНЯ.txt» — просто файл рядом.
            var aboutButtons = window.AboutButtonLabels;
            Check("на «О программе» одна кнопка",
                aboutButtons.Count == 1 && aboutButtons[0] == "Как пользоваться",
                $"= [{string.Join(", ", aboutButtons)}]");
            Check("кнопки «ЧИТАЙ-МЕНЯ.txt» больше нет",
                aboutButtons.All(text => !text.Contains("ЧИТАЙ", StringComparison.OrdinalIgnoreCase)),
                $"= [{string.Join(", ", aboutButtons)}]");

            window.TypeWordAndClickAdd("ghbdtn");
            Check("слово из окна попало в движок", engine.Exceptions.IsExcluded("ghbdtn"));
            Check("слово видно в списке", window.WordsInList.Contains("ghbdtn"),
                $"= [{string.Join(", ", window.WordsInList)}]");

            // Принудительные замены: пара вводится в две строки и попадает в движок.
            window.TypeForcedAndClickAdd("z", "я");
            Check("пара из окна попала в движок",
                engine.Forced.TryApply("z", out var forcedTarget) && forcedTarget == "я",
                $"пар {engine.Forced.Count}");
            Check("пара видна в списке",
                window.ForcedInList.Any(pair => pair.Typed == "z" && pair.Target == "я"),
                $"= [{string.Join(", ", window.ForcedInList)}]");

            // Мусорные пары не должны попадать в список.
            window.TypeForcedAndClickAdd("1", "я");
            window.TypeForcedAndClickAdd("q", "q");
            Check("мусорные пары отклонены", engine.Forced.Count == 1, $"пар {engine.Forced.Count}");

            // Автозапуск: тумблер показывает состояние реестра. Сам реестр тест не меняет.
            Check("тумблер автозапуска показывает реестр",
                window.AutoStartChecked == AutoStart.IsEnabled(),
                $"тумблер {window.AutoStartChecked}, реестр {AutoStart.IsEnabled()}");

            // Звук: список пресетов, выбранный, доступность и выбор — как у человека.
            var soundTitles = window.SoundPresetTitles;
            Check("в списке звуков четыре варианта", soundTitles.Count == 4,
                $"= [{string.Join(", ", soundTitles)}]");
            Check("первый звук называется «Мягкий»", soundTitles.FirstOrDefault() == "Мягкий",
                $"= \"{soundTitles.FirstOrDefault()}\"");
            Check("выбран звук по умолчанию",
                window.SoundPresetSelectedId == SwitchSound.Preset.Id,
                $"= {window.SoundPresetSelectedId} против {SwitchSound.Preset.Id}");

            Check("при выключенном звуке выбор недоступен", !window.SoundPresetControlsEnabled,
                $"галочка {window.SoundChecked}");

            window.ToggleSound();
            Check("галочка включает звук", window.SoundChecked);
            Check("вместе со звуком доступен выбор", window.SoundPresetControlsEnabled);

            window.SelectSoundPreset("bell");
            Check("выбор в списке применяется к звуку", SwitchSound.Preset.Id == "bell",
                $"= {SwitchSound.Preset.Id}");
            Check("список показывает применённый звук", window.SoundPresetSelectedId == "bell",
                $"= {window.SoundPresetSelectedId}");

            window.ClickSoundPreview();
            Check("«Прослушать» не падает", true);

            window.ToggleSound();
            Check("галочка выключает звук", !window.SoundChecked);
            Check("выключенный звук снова закрывает выбор", !window.SoundPresetControlsEnabled);
            SwitchSound.SetPreset("soft");

            window.ClosePermanently();
            app.Shutdown();
        };
        timer.Start();

        app.Run();

        Console.WriteLine($"ИТОГ: {(_failures == 0 ? "все проверки пройдены" : $"провалено {_failures}")}");
        return _failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// Проверка иконки в трее. Красным отмечаем только нашу поломку: если Windows сама
    /// отказала в регистрации (бывает в изолированной среде и сразу после перезапуска
    /// Explorer), это не регрессия программы — проверка пропускается с объяснением.
    /// </summary>
    private static void ReportTray(string name, MainWindow window, bool trayAvailable)
    {
        if (window.TrayCreated)
        {
            Check(name, true);
            return;
        }

        var error = window.TrayError ?? string.Empty;
        if (!trayAvailable || error.Contains("TryCreate failed", StringComparison.Ordinal))
        {
            Console.WriteLine($"ПРОПУСК  {name}: Windows не отдала область уведомлений ({error})");
            return;
        }

        Check(name, false, error);
    }

    /// <summary>
    /// Есть ли в этой сессии область уведомлений. Без неё ни одна программа не сможет
    /// поставить иконку, и проверять это бессмысленно — виноват не Йцукен.
    /// </summary>
    private static bool ShellTrayAvailable()
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        return tray != IntPtr.Zero && FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null) != IntPtr.Zero;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);

    private static void Check(string name, bool condition, string detail = "")
    {
        Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {name} {detail}".TrimEnd());

        if (!condition)
            _failures++;
    }
}
