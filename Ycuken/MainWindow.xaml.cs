using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ycuken.Core;
using Ycuken.Input;

namespace Ycuken;

public partial class MainWindow : Window
{
    private readonly SwitcherEngine _engine;
    private readonly ObservableCollection<string> _log;
    private readonly ObservableCollection<string> _words = new();
    private readonly ObservableCollection<string> _processes = new();
    private readonly ObservableCollection<ForcedPair> _forced = new();
    private bool _allowClose;
    private DispatcherTimer? _layoutWatch;
    private bool _trayHintShown;
    private bool _syncingUi;
    private MenuItem? _autoStartItem;
    private MenuItem? _autoConvertItem;
    private MenuItem? _soundItem;
    private readonly AppSettings? _settings;
    private DispatcherTimer? _trayWatch;
    private DateTime _nextTrayAttemptAt = DateTime.MinValue;
    private int _trayAttempts;
    private string? _trayError;

    // Индексы вкладок: по ним же ходят пункты меню трея.
    // Вкладок три: «Общие», «Настройки», «О программе».
    private const int SettingsTab = 1;
    private const int AboutTab = 2;

    // Короткие подписи для сводки на «Общих» и в «Помощи»: заголовки действий
    // в Hotkeys слишком длинные для строки «Pause — …».
    private static readonly Dictionary<HotkeyAction, string> ActionSummary = new()
    {
        [HotkeyAction.FixLastWord] = "исправить последнее слово",
        [HotkeyAction.ConvertSelection] = "перевести выделенный текст",
        [HotkeyAction.ToggleCase] = "сменить регистр последнего слова",
        [HotkeyAction.Transliterate] = "транслитерировать слово",
    };

    // Состояние редактора клавиш: какие строки построены и какое действие ждёт нажатия.
    private readonly List<HotkeyRow> _hotkeyRows = new();
    private HotkeyAction? _captureAction;

    // Сводка сочетаний: её видно на «Общих» и в окне инструкции.
    private string _hotkeySummary = string.Empty;

    // Инструкция — отдельное окно, одно на программу.
    private HelpWindow? _helpWindow;

    // Кнопка включения: текст показывает действие, цвет — состояние.
    // Включено — тёмная «остановить», выключено — синяя «запустить».
    private static readonly Brush PowerOnBackground = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55));
    private static readonly Brush PowerOnBorder = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
    private static readonly Brush PowerOffBackground = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly Brush PowerOffBorder = new SolidColorBrush(Color.FromRgb(0x1D, 0x4E, 0xD8));

    public MainWindow(SwitcherEngine engine, ObservableCollection<string> log, AppSettings? settings = null)
    {
        InitializeComponent();

        _engine = engine;
        _log = log;
        _settings = settings;

        TaglineText.Text = Brand.Tagline;
        AboutVersionText.Text = $"Версия {AppVersion()}";

        LogList.ItemsSource = log;
        WordList.ItemsSource = _words;
        ProcessList.ItemsSource = _processes;
        ForcedList.ItemsSource = _forced;

        engine.StateChanged += UpdateStatus;
        UpdateStatus();

        // Обучение слов идёт на потоке клавиатуры, поэтому списки обновляем через диспетчер.
        engine.ExceptionsChanged += () => Dispatcher.BeginInvoke(new Action(RefreshExceptions));
        engine.ForcedChanged += () => Dispatcher.BeginInvoke(new Action(RefreshForced));
        RefreshExceptions();
        RefreshForced();

        // Автозапуск — состояние реестра, а не настройки приложения; читаем при открытии окна.
        _syncingUi = true;
        AutoStartCheck.IsChecked = AutoStart.IsEnabled();
        SoundCheck.IsChecked = _settings?.SoundOn ?? true;
        QuickAddCheck.IsChecked = _settings?.QuickAddOnEveryThirdFix ?? true;

        // Пресет звука: список из SwitchSound, чтобы названия жили в одном месте с синтезом.
        SoundPresetCombo.ItemsSource = SwitchSound.Presets;
        SoundPresetCombo.SelectedValue = SwitchSound.Preset.Id;
        _syncingUi = false;

        SyncSoundUi();
        RefreshHotkeys();

        BuildTrayMenu();
        UpdateAutoStartStatus();
        UpdateTrayStatus();

        Tray.TrayLeftMouseUp += (_, _) => ShowFromTray();
        Tray.TrayMouseDoubleClick += (_, _) => ShowFromTray();

        // Индикатор живой раскладки: видно, что именно делает движок и переключается ли
        // раскладка у активного окна — главный вопрос при жалобе «не переключает».
        _layoutWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _layoutWatch.Tick += (_, _) => UpdateActiveLayout();
        _layoutWatch.Start();
        UpdateActiveLayout();

        // Сторож иконки: если трей её потерял (перезапуск Explorer, сбой Shell_NotifyIcon),
        // программа останется жива, но найти её будет негде — это и выглядит как «вылетела».
        _trayWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _trayWatch.Tick += OnTrayWatch;
        _trayWatch.Start();

        Tabs.SelectionChanged += OnTabChanged;

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void UpdateActiveLayout()
    {
        var hkl = Input.LayoutSwitcher.CurrentForegroundLayout();
        var name = TextSender.DescribeLayout(hkl);
        ActiveLayoutText.Text = name switch
        {
            "RU" => "Раскладка активного окна: RU",
            "EN" => "Раскладка активного окна: EN",
            "нет" => "Раскладка активного окна: —",
            _ => $"Раскладка активного окна: {name}",
        };

        // Подсказка трея показывает то же самое: достаточно навести мышь,
        // чтобы увидеть раскладку, не открывая окно.
        if (!Tray.IsCreated) return;

        try
        {
            Tray.ToolTipText = name is "RU" or "EN"
                ? $"{Brand.Name} — {name}"
                : $"{Brand.Name} — RU/EN";
        }
        catch
        {
            // Подсказка не критична.
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => PrepareTray();

    /// <summary>
    /// Всё, что нужно иконке в трее. Вынесено из Loaded отдельным методом: при автозапуске
    /// окно не показывается вообще, а иконка обязана появиться — иначе программу не найти.
    /// </summary>
    public void PrepareTray()
    {
        EnsureTray();

        Logger.Write($"Tray icon created: {Tray.IsCreated}");

        ShowTrayHintOnce();
        RefreshProcessPicker();

        // Иконка создаётся лениво: сразу после Loaded она может быть ещё не готова.
        var check = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        check.Tick += (_, _) =>
        {
            check.Stop();
            Logger.Write($"Tray icon created (deferred): {Tray.IsCreated}");
        };
        check.Start();
    }

    /// <summary>
    /// Поставить иконку и подсказку трея. Вызывается ещё и сторожем — поэтому сначала
    /// смотрит, не создана ли иконка уже: повторный ForceCreate у H.NotifyIcon — это
    /// лишняя работа и новый TOCTOU-шанс на ошибку.
    ///
    /// Устойчивый идентификатор иконки библиотека выводит из пути к exe сама. Свой
    /// случайный GUID мы не ставим: с ним Windows каждый раз считает иконку новой,
    /// сбрасывает её настройки и может не показать её вовсе.
    /// </summary>
    private void EnsureTray()
    {
        if (Tray.IsCreated)
        {
            try
            {
                Tray.ToolTipText = $"{Brand.Name} — RU/EN";
            }
            catch
            {
                // Подсказка не критична.
            }

            _trayError = null;
            UpdateTrayStatus();
            return;
        }

        try
        {
            Tray.IconSource = LoadTrayIcon();
            Tray.ToolTipText = $"{Brand.Name} — RU/EN";
            Tray.ForceCreate();

            if (Tray.IsCreated)
            {
                _trayError = null;
                _trayAttempts = 0;
                _nextTrayAttemptAt = DateTime.MinValue;
                Logger.Write("Иконка трея создана.");
            }
            else
            {
                _trayError = "Windows не создала иконку";
                Logger.Write("Иконка трея не создана: " + _trayError);
            }
        }
        catch (Exception ex)
        {
            _trayError = ex.Message;
            Logger.Write(ex, "Иконка трея");
        }

        UpdateTrayStatus();
    }

    /// <summary>
    /// Возвращает иконку, если она исчезла из трея. Попытки частые в начале, дальше
    /// всё реже: если Windows не даёт область уведомлений, нет смысла долбить её
    /// каждые десять секунд до конца сеанса.
    /// </summary>
    private void OnTrayWatch(object? sender, EventArgs e)
    {
        if (_allowClose || Tray.IsDisposed) return;

        if (Tray.IsCreated)
        {
            _trayAttempts = 0;
            _nextTrayAttemptAt = DateTime.MinValue;
            return;
        }

        if (DateTime.UtcNow < _nextTrayAttemptAt) return;

        var delay = TimeSpan.FromSeconds(Math.Min(300, 10 * Math.Pow(2, Math.Min(_trayAttempts, 5))));
        _nextTrayAttemptAt = DateTime.UtcNow + delay;
        _trayAttempts++;

        EnsureTray();

        if (Tray.IsCreated)
        {
            _log.Add("Иконка в трее появилась.");
            return;
        }

        if (_trayAttempts == 1)
        {
            Logger.Write("Иконка в трее не создалась — пробую снова. Причина: " + (_trayError ?? "неизвестна"));
        }
        else if (_trayAttempts == 6)
        {
            Logger.Write("Иконка в трее так и не создалась (" + (_trayError ?? "неизвестна") +
                         "); продолжаю пробовать, но реже — раз в пять минут.");
        }
    }

    private void UpdateTrayStatus()
    {
        TrayStatusText.Text = Tray.IsCreated
            ? "Иконка в трее: есть"
            : "Иконка в трее: нет" + (string.IsNullOrEmpty(_trayError) ? string.Empty : " — " + _trayError);
    }

    private void UpdateAutoStartStatus()
    {
        AutoStartStatusText.Text = AutoStart.CurrentMode() switch
        {
            AutoStartMode.Registry => "Автозапуск: включён (реестр)",
            AutoStartMode.StartupShortcut => "Автозапуск: включён (папка «Автозагрузка»)",
            _ => "Автозапуск: выключен",
        };
    }

    /// <summary>
    /// Windows 11 по умолчанию убирает иконки новых программ в переполнение (^ у часов),
    /// и это выглядит как «программа пропала из трея». Один раз объясняем, где искать
    /// и как закрепить, — запоминаем в настройках, чтобы не повторяться.
    /// </summary>
    private void ShowTrayHintOnce()
    {
        if (_settings is null || _settings.TrayHintShownOnce || !Tray.IsCreated) return;

        try
        {
            Tray.ShowNotification(Brand.Name,
                "Я в трее, рядом с часами. Если иконки не видно — она в переполнении (^). " +
                "Закрепить насовсем: Параметры → Персонализация → Панель задач → Другие значки.");

            _settings.TrayHintShownOnce = true;
            _settings.Save();
        }
        catch (Exception ex)
        {
            Logger.Write(ex, "Tray.ShowNotification");
        }
    }

    private static System.Windows.Media.ImageSource LoadTrayIcon()
    {
        var assembly = typeof(MainWindow).Assembly.GetName().Name;
        var uri = new Uri($"pack://application:,,,/{assembly};component/Assets/icon.ico");
        return System.Windows.Media.Imaging.BitmapFrame.Create(uri);
    }

    /// <summary>
    /// Версия для вкладки «О программе». Берём информационную версию из csproj: у неё
    /// нормальный вид «0.5.0», а не «0.5.0.0», и она не меняется от сборки к сборке.
    /// </summary>
    private static string AppVersion()
    {
        var assembly = typeof(MainWindow).Assembly;

        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0]; // SourceLink дописывает «+<commit>»

        return assembly.GetName().Version?.ToString(3) ?? "—";
    }

    private void BuildTrayMenu()
    {
        var menu = new ContextMenu();

        var openItem = new MenuItem { Header = "Открыть " + Brand.Name };
        openItem.Click += (_, _) => ShowFromTray();

        var autoItem = new MenuItem
        {
            Header = "Автопереключение",
            IsCheckable = true,
            IsChecked = _engine.AutoConvert,
        };
        _autoConvertItem = autoItem;
        autoItem.Click += (_, _) =>
        {
            _engine.AutoConvert = autoItem.IsChecked;
            UpdateStatus();
        };

        _soundItem = new MenuItem
        {
            Header = "Звук переключения",
            IsCheckable = true,
            IsChecked = SwitchSound.Enabled,
        };
        _soundItem.Click += (_, _) =>
        {
            SwitchSound.Enabled = _soundItem.IsChecked;
            SyncSoundUi();
            SaveSoundSetting();
        };

        // Одна вкладка на все списки: слова, программы и принудительные пары.
        var dictionariesItem = new MenuItem { Header = "Словари…" };
        dictionariesItem.Click += (_, _) =>
        {
            ShowFromTray();
            Tabs.SelectedIndex = SettingsTab;
            ScrollToDictionaries();
        };

        // Инструкция живёт в своём окне: на вкладке «О программе» осталась только кнопка.
        var helpItem = new MenuItem { Header = "Помощь…" };
        helpItem.Click += (_, _) =>
        {
            ShowFromTray();
            OpenHelp();
        };

        // Клавиши заняты в другой программе — человеку нужно туда, а не в «Общие».
        var keysItem = new MenuItem { Header = "Горячие клавиши…" };
        keysItem.Click += (_, _) =>
        {
            ShowFromTray();
            Tabs.SelectedIndex = SettingsTab;
            ScrollToHotkeys();
        };

        _autoStartItem = new MenuItem
        {
            Header = "Запускать при входе в Windows",
            IsCheckable = true,
            IsChecked = AutoStart.IsEnabled(),
        };
        _autoStartItem.Click += (_, _) =>
        {
            _syncingUi = true;
            AutoStartCheck.IsChecked = _autoStartItem.IsChecked;
            _syncingUi = false;
            OnAutoStartChanged(_autoStartItem, new RoutedEventArgs());
        };

        var exitItem = new MenuItem { Header = "Выход" };
        exitItem.Click += (_, _) => ((App)Application.Current).ExitApplication();

        menu.Items.Add(openItem);
        menu.Items.Add(autoItem);
        menu.Items.Add(_soundItem);
        menu.Items.Add(dictionariesItem);
        menu.Items.Add(keysItem);
        menu.Items.Add(helpItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        Tray.ContextMenu = menu;
    }

    private void UpdateStatus()
    {
        ListenerStatusText.Text = _engine.IsRunning
            ? "Служба клавиатуры: работает"
            : "Служба клавиатуры: остановлена";

        var ru = _engine.RussianLayoutAvailable ? "есть" : "нет";
        var en = _engine.EnglishLayoutAvailable ? "есть" : "нет";
        LayoutsText.Text = $"Раскладки: RU — {ru}, EN — {en}";

        StateText.Text = _engine.AutoConvert
            ? "Состояние: автопереключение включено"
            : "Состояние: автопереключение выключено";

        UpdatePowerButton();
    }

    /// <summary>
    /// Кнопка показывает <b>действие</b>, а не состояние: включено — предлагаем выключить.
    /// Цвет тоже меняется, чтобы её было видно в обоих случаях: «включить» — акцентная,
    /// «выключить» — спокойная (опасное действие не должно выглядеть приманкой).
    /// </summary>
    private void UpdatePowerButton()
    {
        var on = _engine.AutoConvert;

        PowerButton.Content = on ? "Выключить автопереключение" : "Включить автопереключение";
        PowerButton.Background = on ? PowerOnBackground : PowerOffBackground;
        PowerButton.BorderBrush = on ? PowerOnBorder : PowerOffBorder;
        PowerButton.Foreground = Brushes.White;
    }

    private void OnPowerClick(object sender, RoutedEventArgs e)
    {
        var wanted = !_engine.AutoConvert;
        _engine.AutoConvert = wanted;

        if (_autoConvertItem is not null)
            _autoConvertItem.IsChecked = wanted;

        UpdateStatus();
        Note(wanted ? "Автопереключение включено." : "Автопереключение выключено.");
    }

    // --- Исключения -------------------------------------------------------

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // Список работающих программ берём в момент открытия вкладки, а не при старте:
        // к этому моменту он уже актуален.
        if (Tabs.SelectedIndex == SettingsTab && e.OriginalSource == Tabs)
            RefreshProcessPicker();
    }

    private void RefreshExceptions()
    {
        _words.Clear();
        foreach (var word in _engine.Exceptions.Words)
            _words.Add(word);

        _processes.Clear();
        foreach (var process in _engine.ExcludedProcesses
                     .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
            _processes.Add(process);

        WordsHeaderText.Text = _words.Count == 0
            ? "Слова, которые не переключаю"
            : $"Слова, которые не переключаю — {_words.Count}";

        WordsEmptyHint.Visibility = _words.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WordList.Visibility = _words.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        ProcessesHeaderText.Text = $"Программы, где переключение выключено — {_processes.Count}";
        ProcessesEmptyHint.Visibility = _processes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProcessList.Visibility = _processes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshForced()
    {
        _forced.Clear();
        foreach (var pair in _engine.Forced.Pairs)
            _forced.Add(pair);

        ForcedHeaderText.Text = _forced.Count == 0
            ? "Слова, которые переключаю всегда"
            : $"Слова, которые переключаю всегда — {_forced.Count}";

        ForcedEmptyHint.Visibility = _forced.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ForcedList.Visibility = _forced.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnForcedInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        AddForcedFromInput();
    }

    private void OnAddForcedClick(object sender, RoutedEventArgs e) => AddForcedFromInput();

    private void AddForcedFromInput()
    {
        var typed = ForcedTypedInput.Text.Trim();
        var target = ForcedTargetInput.Text.Trim();

        if (typed.Length == 0 || target.Length == 0)
        {
            Note("Замена: заполните обе стороны.");
            (typed.Length == 0 ? ForcedTypedInput : ForcedTargetInput).Focus();
            return;
        }

        var outcome = _engine.AddForcedPair(typed, target);

        switch (outcome.Status)
        {
            case ForcedAddStatus.Added:
                ForcedTypedInput.Clear();
                ForcedTargetInput.Clear();
                RefreshForced();
                ForcedTypedInput.Focus();
                break;

            case ForcedAddStatus.Duplicate:
                Note($"Замена: «{typed}» уже есть в списке.");
                break;

            case ForcedAddStatus.NotTypedWord:
                Note("Замена: слева нужно слово из букв — без пробелов, цифр и знаков.");
                break;

            case ForcedAddStatus.NotTargetWord:
                Note("Замена: справа нужно слово из букв — без пробелов, цифр и знаков.");
                break;

            case ForcedAddStatus.SameWord:
                Note("Замена: обе стороны совпадают — заменять нечего.");
                break;
        }
    }

    private void OnRemoveForcedClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string typed }) return;

        _engine.RemoveForcedPair(typed);
        RefreshForced();
    }

    private void OnAutoStartChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingUi) return;

        var wanted = AutoStartCheck.IsChecked == true;
        var done = wanted ? AutoStart.Enable() : AutoStart.Disable();

        if (!done)
        {
            var reason = string.IsNullOrWhiteSpace(AutoStart.LastError)
                ? string.Empty
                : " " + AutoStart.LastError;

            Note((wanted ? "Автозапуск: не удалось включить." : "Автозапуск: не удалось выключить.") + reason);
            Logger.Write("Автозапуск: не удалось " + (wanted ? "включить" : "выключить") + "." + reason);

            // Тумблер должен показывать то, что есть на самом деле.
            _syncingUi = true;
            AutoStartCheck.IsChecked = AutoStart.IsEnabled();
            _syncingUi = false;
            UpdateAutoStartStatus();

            if (_autoStartItem is not null)
                _autoStartItem.IsChecked = AutoStart.IsEnabled();

            return;
        }

        var mode = AutoStart.CurrentMode();
        Note(wanted
            ? mode == AutoStartMode.StartupShortcut
                ? $"Автозапуск включён ярлыком в папке «Автозагрузка»: {AutoStart.ExecutablePath}"
                : $"Автозапуск включён: {AutoStart.ExecutablePath}"
            : "Автозапуск выключен.");

        UpdateAutoStartStatus();

        if (_autoStartItem is not null)
            _autoStartItem.IsChecked = AutoStart.IsEnabled();
    }

    private void OnSoundChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingUi) return;

        SwitchSound.Enabled = SoundCheck.IsChecked == true;
        SyncSoundUi();
        SaveSoundSetting();
    }

    /// <summary>
    /// Привести галочку, список пресетов и пункт меню трея к текущему состоянию.
    /// Пресет и «Прослушать» живут только вместе со звуком: незачем выбирать то,
    /// что выключено.
    /// </summary>
    private void SyncSoundUi()
    {
        _syncingUi = true;
        SoundCheck.IsChecked = SwitchSound.Enabled;
        SoundPresetCombo.IsEnabled = SwitchSound.Enabled;
        SoundPreviewButton.IsEnabled = SwitchSound.Enabled;
        _syncingUi = false;

        if (_soundItem is not null)
            _soundItem.IsChecked = SwitchSound.Enabled;
    }

    /// <summary>
    /// Смена звука: применяем и сразу проигрываем — иначе выбирать пришлось бы на слух
    /// при следующем переключении раскладки.
    /// </summary>
    private void OnSoundPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi) return;
        if (SoundPresetCombo.SelectedItem is not SwitchSound.PresetInfo preset) return;
        if (ReferenceEquals(preset, SwitchSound.Preset)) return;

        SwitchSound.Preset = preset;
        SaveSoundSetting();
        SwitchSound.Preview();
    }

    private void OnPreviewSoundClick(object sender, RoutedEventArgs e) => SwitchSound.Preview();

    private void SaveSoundSetting()
    {
        if (_settings is null) return;

        _settings.SoundOn = SwitchSound.Enabled;
        _settings.SoundPreset = SwitchSound.Preset.Id;
        _settings.Save();
    }

    private void RefreshProcessPicker()
    {
        var typed = ProcessPicker.Text;
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.MainWindowHandle == IntPtr.Zero) continue;

                var name = process.ProcessName;
                if (string.Equals(name, Brand.LatinName, StringComparison.OrdinalIgnoreCase)) continue;
                names.Add(name);
            }
            catch
            {
                // Процесс мог закрыться между перечислением и чтением имени.
            }
            finally
            {
                process.Dispose();
            }
        }

        ProcessPicker.ItemsSource = names.ToList();
        ProcessPicker.Text = typed;
    }

    private void OnWordInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;

        e.Handled = true;
        AddWordFromInput();
    }

    private void OnAddWordClick(object sender, RoutedEventArgs e) => AddWordFromInput();

    private void AddWordFromInput()
    {
        var word = WordInput.Text.Trim();
        if (word.Length == 0)
        {
            WordInput.Focus();
            return;
        }

        if (_engine.Exceptions.IsExcluded(word))
        {
            Note($"«{word}» уже в исключениях.");
            return;
        }

        _engine.AddExcludedWord(word);
        WordInput.Clear();
        RefreshExceptions();
        WordInput.Focus();
    }

    private void OnRemoveWordClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string word }) return;

        _engine.RemoveExcludedWord(word);
        RefreshExceptions();
    }

    private void OnAddProcessClick(object sender, RoutedEventArgs e)
    {
        var name = NormalizeProcessName(ProcessPicker.Text);
        if (name.Length == 0)
        {
            Note("Сначала выберите программу или впишите имя процесса.");
            return;
        }

        if (_engine.ExcludedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Note($"{name} уже в списке исключений.");
            return;
        }

        _engine.AddExcludedProcess(name);
        ProcessPicker.Text = string.Empty;
        RefreshExceptions();
    }

    private void OnRemoveProcessClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string process }) return;

        _engine.RemoveExcludedProcess(process);
        RefreshExceptions();
    }

    /// <summary>Из поля ввода можно получить и путь к exe, и «notepad.exe» — оставляем имя.</summary>
    private static string NormalizeProcessName(string raw)
    {
        var name = raw.Trim().Trim('"');
        if (name.Length == 0) return string.Empty;

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        var slash = name.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) name = name[(slash + 1)..];

        return name.Trim();
    }

    private void Note(string message) => _log.Add(message);

    private void OnHideClick(object sender, RoutedEventArgs e) => HideToTray();

    private void HideToTray()
    {
        if (!Tray.IsCreated)
            EnsureTray();

        // Скрыться без иконки — значит потерять программу: окна нет, иконки нет,
        // запустить заново не даст единственный экземпляр. Лучше оставить окно.
        if (!Tray.IsCreated)
        {
            Note("Иконка в трее не создалась — окно оставил открытым, иначе программу будет не найти.");
            Logger.Write("Скрытие отменено: иконки в трее нет (" + (_trayError ?? "без ошибки") + ").");
            return;
        }

        Hide();

        if (_trayHintShown) return;
        _trayHintShown = true;

        // Windows 11 прячет иконки новых программ в переполнение (^ у часов).
        // Один раз объясняем это словами, иначе выглядит как «программа пропала».
        try
        {
            Tray.ShowNotification(Brand.Name,
                "Продолжаю работать в трее. Если иконки не видно — она в переполнении рядом с часами.");
        }
        catch (Exception ex)
        {
            Logger.Write(ex, "Tray.ShowNotification");
        }
    }

    private void OnExitClick(object sender, RoutedEventArgs e) =>
        ((App)Application.Current).ExitApplication();

    private void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        Activate();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;

        e.Cancel = true;
        HideToTray();
    }

    public void ClosePermanently()
    {
        _allowClose = true;

        _trayWatch?.Stop();
        _layoutWatch?.Stop();

        Tray.Dispose();
        Close();
    }

    // Для smoke-теста UI: проверяем, что иконка в трее реально создалась и подсказка встала.
    public bool TrayCreated => Tray.IsCreated;

    /// <summary>Почему иконка не создалась (для smoke-теста и диагностики). null — создалась.</summary>
    public string? TrayError => _trayError;

    public string? TrayToolTip => Tray.ToolTipText;

    // Для smoke-теста исключений: ведём себя как человек — печатаем в поле и жмём кнопку.
    public int TabsCount => Tabs.Items.Count;

    public void TypeWordAndClickAdd(string word)
    {
        WordInput.Text = word;
        WordAddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, WordAddButton));
    }

    public IReadOnlyList<string> WordsInList => _words.ToList();

    public IReadOnlyList<string> ProcessesInList => _processes.ToList();

    // Для smoke-теста принудительных замен: те же действия, что у человека.
    public void TypeForcedAndClickAdd(string typed, string target)
    {
        ForcedTypedInput.Text = typed;
        ForcedTargetInput.Text = target;
        ForcedAddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, ForcedAddButton));
    }

    public IReadOnlyList<ForcedPair> ForcedInList => _forced.ToList();

    public bool AutoStartChecked => AutoStartCheck.IsChecked == true;

    public string TrayStatusLabel => TrayStatusText.Text;

    public string AutoStartStatusLabel => AutoStartStatusText.Text;

    /// <summary>Для проверки на живой машине: нажать тумблер автозапуска, как это делает человек.</summary>
    public void ToggleAutoStart() => AutoStartCheck.IsChecked = AutoStartCheck.IsChecked != true;

    // Для smoke-теста «Общих» и «О программе»: заголовки вкладок, текст кнопки, версия, автор.
    public IReadOnlyList<string> TabHeaders =>
        Tabs.Items.OfType<TabItem>().Select(item => item.Header as string ?? string.Empty).ToList();

    public string PowerButtonLabel => PowerButton.Content as string ?? string.Empty;

    public void ClickPower() => PowerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, PowerButton));

    // Для снимков и smoke-теста: открыть нужную вкладку, не повторяя индексы в коде.
    public void SelectTab(int index) => Tabs.SelectedIndex = index;

    public string AboutVersionLabel => AboutVersionText.Text;

    public string AboutAuthorLabel => AboutAuthorText.Text;

    /// <summary>
    /// Кнопки на вкладке «О программе». Должна остаться одна — «Как пользоваться»:
    /// «ЧИТАЙ-МЕНЯ.txt» рядом с программой открывается из проводника, а не из окна.
    /// </summary>
    public IReadOnlyList<string> AboutButtonLabels
    {
        get
        {
            Tabs.SelectedIndex = AboutTab;
            UpdateLayout();

            var found = new List<string>();
            CollectButtons(AboutScroll, found);
            return found;
        }
    }

    private static void CollectButtons(DependencyObject? node, List<string> into)
    {
        if (node is null) return;

        if (node is Button { Content: string text }) into.Add(text);

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            CollectButtons(System.Windows.Media.VisualTreeHelper.GetChild(node, i), into);
        }
    }

    // Инструкция — отдельное окно (HelpWindow): её текст и путь к журналу живут там.

    public IReadOnlyList<string> TrayMenuHeaders =>
        Tray.ContextMenu?.Items.OfType<MenuItem>()
            .Select(item => item.Header as string ?? string.Empty)
            .ToList()
        ?? new List<string>();

    // --- Инструкция ----------------------------------------------------------

    /// <summary>
    /// Открыть «Как пользоваться». Окно одно: повторный вызов поднимает уже открытое,
    /// иначе на каждый клик появлялось бы новое.
    /// </summary>
    public HelpWindow OpenHelp()
    {
        if (_helpWindow is { IsLoaded: true } existing)
        {
            existing.Activate();
            return existing;
        }

        var help = new HelpWindow
        {
            HotkeySummary = _hotkeySummary,
            LogPath = Logger.LogPath,
        };

        // Владелец нужен, чтобы инструкция не терялась за главным окном; невидимое
        // окно владельцем быть не может.
        if (IsVisible) help.Owner = this;

        _helpWindow = help;
        help.Closed += (_, _) => _helpWindow = null;
        help.Show();
        return help;
    }

    public bool HelpIsOpen => _helpWindow is { IsLoaded: true };

    // Для smoke-теста прокрутки: страница длиннее окна и полоса прокрутки на месте.
    public double OverviewScrollableHeight
    {
        get
        {
            Tabs.SelectedIndex = 0;
            UpdateLayout();
            return OverviewScroll.ScrollableHeight;
        }
    }

    public double SettingsScrollableHeight
    {
        get
        {
            Tabs.SelectedIndex = SettingsTab;
            UpdateLayout();
            return SettingsScroll.ScrollableHeight;
        }
    }

    public bool OverviewScrollBarVisible
    {
        get
        {
            Tabs.SelectedIndex = 0;
            UpdateLayout();
            return OverviewScroll.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        }
    }

    private void OnOpenHelpClick(object sender, RoutedEventArgs e) => OpenHelp();

    // --- Прокрутка -----------------------------------------------------------

    /// <summary>Показать раздел словарей: меню трея ведёт прямо к нему, а страница длинная.</summary>
    public void ScrollToDictionaries() => BringIntoView(DictionariesSection);

    /// <summary>Поднять страницу настроек к самому верху, к клавишам.</summary>
    public void ScrollToHotkeys() => BringIntoView(KeyBindingsPanel);

    /// <summary>
    /// Прокрутить страницу так, чтобы элемент оказался у верхнего края: BringIntoView
    /// сам выбирает минимальный сдвиг и оставляет заголовок раздела внизу экрана.
    /// </summary>
    private void BringIntoView(FrameworkElement target)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            try
            {
                var page = FindAncestor<ScrollViewer>(target);
                if (page is null) return;

                var top = target.TransformToAncestor(page).Transform(new Point(0, 0)).Y;
                var offset = page.VerticalOffset + top - 8;
                page.ScrollToVerticalOffset(Math.Max(0, Math.Min(offset, page.ScrollableHeight)));
            }
            catch (Exception ex)
            {
                Logger.Write(ex, "ScrollToSection");
            }
        }));
    }

    /// <summary>
    /// Колесо над выпадающим списком не должно менять значение: человек листает страницу
    /// и не ждёт, что настройка поменяется сама. Прокручиваем страницу.
    /// </summary>
    private void OnComboPreviewWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: true }) return;
        ForwardWheelToPage(sender, e);
    }

    /// <summary>
    /// Колесо над списком листает список, пока ему есть куда; на краю — страницу.
    /// Иначе прокрутка «застревает»: колесо крутится, а экран стоит.
    /// </summary>
    private void OnListPreviewWheel(object sender, MouseWheelEventArgs e)
    {
        var inner = FindDescendant<ScrollViewer>(sender as DependencyObject);
        if (inner is null || inner.ScrollableHeight <= 0.5)
        {
            ForwardWheelToPage(sender, e);
            return;
        }

        var atTop = inner.VerticalOffset <= 0.5 && e.Delta > 0;
        var atBottom = inner.VerticalOffset >= inner.ScrollableHeight - 0.5 && e.Delta < 0;
        if (atTop || atBottom)
            ForwardWheelToPage(sender, e);
    }

    private static void ForwardWheelToPage(object sender, MouseWheelEventArgs e)
    {
        var page = FindAncestor<ScrollViewer>(sender as DependencyObject);
        if (page is null) return;

        e.Handled = true;
        page.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = MouseWheelEvent,
            Source = page,
        });
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match) return match;
            node = node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return null;
    }

    private static T? FindDescendant<T>(DependencyObject? node) where T : DependencyObject
    {
        if (node is null) return null;

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
            if (child is T match) return match;

            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }

        return null;
    }

    // Для smoke-теста звука: список пресетов, выбранный, доступность и действия человека.
    public IReadOnlyList<string> SoundPresetTitles =>
        SoundPresetCombo.Items.OfType<SwitchSound.PresetInfo>().Select(preset => preset.Title).ToList();

    public string? SoundPresetSelectedId => SoundPresetCombo.SelectedValue as string;

    public bool SoundPresetControlsEnabled => SoundPresetCombo.IsEnabled && SoundPreviewButton.IsEnabled;

    public bool SoundChecked => SoundCheck.IsChecked == true;

    public void SelectSoundPreset(string id) => SoundPresetCombo.SelectedValue = id;

    public void ToggleSound() => SoundCheck.IsChecked = SoundCheck.IsChecked != true;

    public void ClickSoundPreview() =>
        SoundPreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, SoundPreviewButton));

    // --- Горячие клавиши -----------------------------------------------------

    /// <summary>Строка редактора: действие, текущее сочетание и две кнопки.</summary>
    private sealed record HotkeyRow(HotkeyAction Action, TextBlock Label, Button ChangeButton, Button ResetButton);

    /// <summary>
    /// Построить список действий заново. Список небольшой (четыре строки), поэтому
    /// пересобирать его проще и надёжнее, чем поддерживать привязки в XAML.
    /// </summary>
    private void RefreshHotkeys()
    {
        KeyBindingsPanel.Children.Clear();
        _hotkeyRows.Clear();

        foreach (var binding in _engine.KeyBindings.OrderBy(b => b.Action))
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = Hotkeys.TitleOf(binding.Action),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            left.Children.Add(new TextBlock
            {
                Text = Hotkeys.HintOf(binding.Action),
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0),
            });

            var label = new TextBlock
            {
                Text = binding.Describe(),
                FontFamily = new FontFamily("Consolas"),
                Margin = new Thickness(0, 4, 0, 0),
            };
            left.Children.Add(label);

            var change = new Button
            {
                Content = "Изменить",
                Height = 28,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var reset = new Button
            {
                Content = "Сброс",
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var row = new HotkeyRow(binding.Action, label, change, reset);
            change.Click += (_, _) => BeginCapture(row.Action);
            reset.Click += (_, _) => ResetHotkey(row.Action);

            Grid.SetColumn(left, 0);
            Grid.SetColumn(change, 1);
            Grid.SetColumn(reset, 2);

            grid.Children.Add(left);
            grid.Children.Add(change);
            grid.Children.Add(reset);

            KeyBindingsPanel.Children.Add(grid);
            _hotkeyRows.Add(row);
        }

        UpdateHotkeySummary();
    }

    /// <summary>Сводка действующих сочетаний на «Общих» и в «Помощи».</summary>
    private void UpdateHotkeySummary()
    {
        string Of(HotkeyAction action)
        {
            var binding = _engine.KeyBindings.FirstOrDefault(b => b.Action == action);
            var keys = binding is null ? "не назначено" : binding.Describe();
            return $"{keys} — {ActionSummary[action]}";
        }

        HotkeyFixText.Text = Of(HotkeyAction.FixLastWord);
        HotkeySelectionText.Text = Of(HotkeyAction.ConvertSelection);
        HotkeyCaseText.Text = Of(HotkeyAction.ToggleCase);
        HotkeyTranslitText.Text = Of(HotkeyAction.Transliterate);

        _hotkeySummary =
            Of(HotkeyAction.FixLastWord) + Environment.NewLine +
            Of(HotkeyAction.ConvertSelection) + Environment.NewLine +
            Of(HotkeyAction.ToggleCase) + Environment.NewLine +
            Of(HotkeyAction.Transliterate);

        // Инструкция открыта — её список сочетаний тоже должен быть свежим.
        if (_helpWindow is { IsLoaded: true } help)
            help.HotkeySummary = _hotkeySummary;
    }

    /// <summary>Перейти в режим «жду сочетание»: следующее нажатие станет назначением.</summary>
    private void BeginCapture(HotkeyAction action)
    {
        CancelCapture();

        _captureAction = action;

        var row = _hotkeyRows.FirstOrDefault(r => r.Action == action);
        if (row is not null)
        {
            row.Label.Text = "Нажмите сочетание… (Esc — отмена)";
            row.ChangeButton.Content = "Жду…";
        }

        Note($"{Hotkeys.TitleOf(action)}: нажмите сочетание клавиш.");
    }

    private void CancelCapture()
    {
        if (_captureAction is null) return;

        _captureAction = null;
        RefreshHotkeys();
    }

    /// <summary>
    /// Перехват нажатия в режиме назначения. Срабатывает раньше всех остальных
    /// обработчиков окна, поэтому нажатие не успевает ничего нажать.
    /// </summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_captureAction is not { } action)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        e.Handled = true;

        if (e.Key == Key.Escape)
        {
            CancelCapture();
            Note("Назначение отменено.");
            return;
        }

        // Модификатор сам по себе ничего не назначает: ждём настоящую клавишу.
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
        {
            return;
        }

        var vk = (uint)KeyInterop.VirtualKeyFromKey(e.Key);
        if (!Hotkeys.TryGetName(vk, out var name))
        {
            Note("Эту клавишу назначить нельзя: выберите Pause, ScrollLock, F1–F12, стрелку или букву с Ctrl/Alt/Shift.");
            return;
        }

        var modifiers = Keyboard.Modifiers;
        var error = TryAssignHotkey(
            action,
            modifiers.HasFlag(ModifierKeys.Shift),
            modifiers.HasFlag(ModifierKeys.Control),
            modifiers.HasFlag(ModifierKeys.Alt),
            modifiers.HasFlag(ModifierKeys.Windows),
            name);

        if (error is not null)
        {
            Note(error);
            return;
        }

        _captureAction = null;
        RefreshHotkeys();
    }

    /// <summary>
    /// Назначить сочетание. Возвращает текст ошибки или null, если назначено.
    /// Отдельный метод (а не только клавиатура) — чтобы можно было проверить
    /// в smoke-тесте без живого нажатия.
    /// </summary>
    public string? TryAssignHotkey(HotkeyAction action, bool shift, bool ctrl, bool alt, bool win, string keyName)
    {
        var error = Hotkeys.Validate(shift, ctrl, alt, win, keyName);
        if (error is not null) return error;

        var candidate = new HotkeyBinding
        {
            Action = action,
            Keys = Hotkeys.Build(shift, ctrl, alt, win, keyName),
        };

        var conflict = Hotkeys.FindConflict(_engine.KeyBindings, candidate);
        if (conflict is not null) return conflict;

        var updated = _engine.KeyBindings
            .Where(binding => binding.Action != action)
            .Select(binding => binding.Clone())
            .ToList();
        updated.Add(candidate);

        ApplyKeyBindings(updated);
        Note($"{Hotkeys.TitleOf(action)}: {candidate.Describe()}");
        return null;
    }

    private void ResetHotkey(HotkeyAction action)
    {
        var fallback = Hotkeys.Defaults().First(binding => binding.Action == action);
        var conflict = Hotkeys.FindConflict(_engine.KeyBindings, fallback);
        if (conflict is not null)
        {
            Note(conflict);
            return;
        }

        var updated = _engine.KeyBindings
            .Where(binding => binding.Action != action)
            .Select(binding => binding.Clone())
            .ToList();
        updated.Add(fallback);

        ApplyKeyBindings(updated);
        Note($"{Hotkeys.TitleOf(action)}: {fallback.Describe()}");
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        ApplyKeyBindings(Hotkeys.Defaults());
        Note("Клавиши возвращены к умолчаниям.");
    }

    /// <summary>
    /// Применить список клавиш через приложение: там же он уходит в движок
    /// и в настройки, чтобы не было двух источников правды.
    /// </summary>
    private void ApplyKeyBindings(IReadOnlyList<HotkeyBinding> bindings)
    {
        _captureAction = null;

        if (Application.Current is App app)
            app.ApplyKeyBindings(bindings);
        else
            _engine.KeyBindings = Hotkeys.Normalize(bindings);

        RefreshHotkeys();
    }

    private void OnQuickAddChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || _settings is null) return;

        _settings.QuickAddOnEveryThirdFix = QuickAddCheck.IsChecked == true;
        _settings.Save();

        Note(_settings.QuickAddOnEveryThirdFix
            ? "Окно быстрого добавления включено: после каждого третьего исправления."
            : "Окно быстрого добавления выключено.");
    }

    // Для smoke-теста клавиш: что показано в строках и как ведёт себя назначение.
    public IReadOnlyList<string> HotkeyLabels => _hotkeyRows.Select(row => row.Label.Text).ToList();

    public void BeginHotkeyCapture(HotkeyAction action) => BeginCapture(action);

    public void CancelHotkeyCapture() => CancelCapture();

    public string? CapturingAction => _captureAction?.ToString();

    public bool QuickAddChecked => QuickAddCheck.IsChecked == true;

    public void ToggleQuickAdd() => QuickAddCheck.IsChecked = QuickAddCheck.IsChecked != true;

    public List<HotkeyBinding> CurrentKeyBindings => _engine.KeyBindings.Select(b => b.Clone()).ToList();

    public string HotkeySummaryText => _hotkeySummary;
}
