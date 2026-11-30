using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Ycuken.Core;

namespace Ycuken;

public partial class App : Application
{
    /// <summary>
    /// Срабатывает сразу при создании объекта App, до OnStartup.
    /// Нужно, чтобы отличать падение до старта приложения от падения внутри него.
    /// </summary>
    static App()
    {
        try
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Ycuken-boot.log");
            System.IO.File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  App ctor{Environment.NewLine}");
        }
        catch
        {
            // Диагностика не должна мешать запуску.
        }
    }

    private Mutex? _mutex;
    private EventWaitHandle? _showRequest;
    private EventWaitHandle? _showAck;
    private SwitcherEngine? _engine;
    private MainWindow? _window;
    private AppSettings _settings = new();
    private Timer? _heartbeat;

    /// <summary>Сколько ручных исправлений накопилось с прошлого показа окна.</summary>
    private int _fixesSinceQuickAdd;

    private QuickFixWindow? _quickFixWindow;

    private const string MutexName = "Ycuken_SingleInstance_9F2A1C";
    private const string ShowRequestName = "Ycuken_ShowWindow_9F2A1C";
    private const string ShowAckName = "Ycuken_ShowWindowAck_9F2A1C";

    public SwitcherEngine Engine => _engine!;

    public ObservableCollection<string> LogEntries { get; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        Logger.Write($"=== {Brand.Name} start ===");

        // При автозапуске окна может не быть вовсе, а программа должна продолжать работать
        // в трее, поэтому выход — только явный, из меню.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Logger.Write(args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()),
                "AppDomain.UnhandledException");

        // Исключения в задачах по умолчанию тихо ждут сборки мусора; без этой подписки
        // они появляются только как «приложение исчезло». Пишем их сразу.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Write(args.Exception, "TaskScheduler.UnobservedTaskException");
            args.SetObserved();
        };

        // Выход процесса и завершение сеанса Windows — единственные события, по которым
        // видно, что программа погасла не сама: в журнале останется хотя бы след.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            Logger.Write("ProcessExit");
            SessionGuard.End();
        };

        SessionEnding += (_, _) => Logger.Write("Windows завершает сеанс — выходим штатно.");

        DispatcherUnhandledException += (_, args) =>
        {
            // Обработчик ошибки сам не должен падать: исключение внутри него убивает
            // процесс уже без всяких сообщений — ровно то, на что жалуются как
            // «программа вылетела и ничего не сказала».
            try
            {
                Logger.Write(args.Exception.ToString(), "DispatcherUnhandledException");
                LogEntries.Add("Ошибка окна: " + Describe(args.Exception).Trim());
                MessageBox.Show("Непредвиденная ошибка:\n\n" + Describe(args.Exception),
                    Brand.Name, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // Показать не получилось — ошибка всё равно уже записана в лог.
            }

            args.Handled = true;
        };

        base.OnStartup(e);

        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            // Второй запуск не должен выглядеть как поломка. Просим работающий экземпляр
            // показать окно (даже если его иконка уехала в переполнение трея). Если он
            // не ответил — значит, висит: тогда имеет смысл завершить его и запуститься
            // самим, иначе программа навсегда останется «не запускающейся».
            if (TryRequestShow(TimeSpan.FromSeconds(3)))
            {
                Logger.Write("Второй экземпляр — попросили показать окно первого, выходим.");
                Shutdown();
                return;
            }

            Logger.Write("Работающая копия не показала окно — считаю её зависшей и завершаю.");

            // Держатель мьютекса мог умереть сам (аварийно), не ответив на запрос:
            // тогда свой handle — единственное, что не даёт объекту исчезнуть, и
            // TryTakeOverMutex освободит его без всякого «завершить чужой процесс».
            var killed = TakeOverStaleInstance();

            if (!TryTakeOverMutex(out var acquired))
            {
                Logger.Write("Зависшую копию завершить не удалось — выходим.");
                MessageBox.Show(
                    $"{Brand.Name} уже запущен, но не отвечает. Завершите его в диспетчере задач и запустите снова.",
                    Brand.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }

            _mutex = acquired;
            Logger.Write(killed
                ? "Зависшая копия завершена — продолжаю запуск."
                : "Мьютекс освободился сам — продолжаю запуск.");
        }

        StartShowRequestListener();

        // Метка сеанса ставится после проверки единственного экземпляра: второй запуск
        // не должен затирать отметки работающей программы и выглядеть как её падение.
        var previousSession = SessionGuard.Begin();
        if (!string.IsNullOrEmpty(previousSession))
        {
            Logger.Write(previousSession);
            LogEntries.Add(previousSession);
        }

        // Раз в минуту отмечаем, что живы: без этого «программа вылетела» невозможно
        // отличить от «её закрыли» — не остаётся даже времени последнего вздоха.
        _heartbeat = new System.Threading.Timer(
            _ => SessionGuard.Beat(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

        _settings = AppSettings.Load();
        SwitchSound.Enabled = _settings.SoundOn;
        SwitchSound.SetPreset(_settings.SoundPreset);

        _engine = new SwitcherEngine
        {
            AutoConvert = _settings.AutoConvert,
            KeyBindings = Hotkeys.Normalize(_settings.KeyBindings),
        };
        _engine.Log += OnEngineLog;
        _engine.ManualFixMade += OnManualFix;

        foreach (var process in _settings.ExcludedProcesses)
            _engine.AddExcludedProcess(process);

        foreach (var word in _settings.ExcludedWords)
            _engine.AddExcludedWord(word);

        foreach (var pair in _settings.ForcedWords)
            _engine.AddForcedPair(pair.Typed, pair.Target);

        _engine.ExceptionsChanged += SaveSettingsFromEngine;
        _engine.ForcedChanged += SaveSettingsFromEngine;

        try
        {
            _engine.Start();
        }
        catch (Exception ex)
        {
            Logger.Write(ex.ToString(), "engine.Start");
            MessageBox.Show($"Не удалось запустить {Brand.Name}:\n\n" + Describe(ex),
                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        try
        {
            _window = new MainWindow(_engine, LogEntries, _settings);
            MainWindow = _window;

            // Автозапуск при входе в Windows не должен открывать окно на весь экран:
            // программа молча встаёт в трей, окно открывается по клику на иконку.
            if (StartInTray(e.Args))
            {
                _window.PrepareTray();
                Logger.Write("Запуск в трей: окно не показываем.");

                // Без иконки такую программу не найти нигде: лучше показать окно,
                // чем остаться невидимым процессом.
                if (!_window.TrayCreated)
                {
                    _window.Show();
                    Logger.Write("Иконка при запуске в трей не создалась — показываю окно.");
                }
            }
            else
            {
                _window.Show();
                Logger.Write("Главное окно показано.");
            }
        }
        catch (Exception ex)
        {
            Logger.Write(ex.ToString(), "MainWindow");
            MessageBox.Show("Не удалось создать окно:\n\n" + Describe(ex),
                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    /// <summary>
    /// Слушает просьбы второго экземпляра показать окно. Отдельная нить, чтобы ожидание
    /// не мешало окну и слушателю: сам обмен всего лишь взводит событие.
    /// </summary>
    private void StartShowRequestListener()
    {
        try
        {
            _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ShowRequestName);
            _showAck = new EventWaitHandle(false, EventResetMode.AutoReset, ShowAckName);

            var listener = new Thread(() =>
            {
                while (_showRequest is not null)
                {
                    try
                    {
                        _showRequest.WaitOne();
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Logger.Write(ex, "ShowRequest.WaitOne");
                        return;
                    }

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Logger.Write("Второй экземпляр попросил показать окно.");
                        ShowMainWindow();
                        AcknowledgeShowRequest();
                    }));
                }
            })
            {
                IsBackground = true,
                Name = "Показ окна по запросу",
            };

            listener.Start();
        }
        catch (Exception ex)
        {
            Logger.Write(ex, "StartShowRequestListener");
        }
    }

    /// <summary>
    /// Подтверждение «окно показал». Второй экземпляр ждёт его, и только по нему
    /// понимает, что работающая копия жива. Без подтверждения он считает её зависшей
    /// и забирает единственный экземпляр себе.
    /// </summary>
    private void AcknowledgeShowRequest()
    {
        try
        {
            _showAck?.Set();
        }
        catch (Exception ex)
        {
            Logger.Write(ex, "Показ окна: подтверждение");
        }
    }

    /// <summary>
    /// Просим работающую копию показать окно и ждём подтверждения. Событие показа
    /// создаётся уже после захвата мьютекса, поэтому сначала ждём его появления —
    /// иначе только что запущенная копия, которая ещё не дошла до подписки, выглядела
    /// бы как зависшая.
    /// </summary>
    private static bool TryRequestShow(TimeSpan timeout)
    {
        try
        {
            EventWaitHandle? request = null;
            EventWaitHandle? ack = null;

            var waitUntil = DateTime.UtcNow + timeout;

            while (DateTime.UtcNow < waitUntil)
            {
                if (EventWaitHandle.TryOpenExisting(ShowRequestName, out request))
                    break;

                Thread.Sleep(100);
            }

            if (request is null)
                return false;

            using (request)
            {
                if (!EventWaitHandle.TryOpenExisting(ShowAckName, out ack))
                    return false;

                using (ack)
                {
                    // Подтверждение могло остаться взведённым от прошлого запроса,
                    // на который никто не ждал: сбрасываем, иначе «показал» соврёт.
                    ack.Reset();
                    request.Set();
                    return ack.WaitOne(timeout);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Write(ex, "Показ окна первого экземпляра");
            return false;
        }
    }

    /// <summary>Завершает копии программы, кроме текущей. true — хоть кого-то завершили.</summary>
    private static bool TakeOverStaleInstance()
    {
        var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath)
                   ?? typeof(App).Assembly.GetName().Name
                   ?? "Ycuken";

        var killed = new List<int>();

        try
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId)
                        continue;

                    try
                    {
                        process.Kill();
                        killed.Add(process.Id);
                    }
                    catch (Exception ex)
                    {
                        Logger.Write(ex, $"Завершение зависшей копии {process.Id}");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Write(ex, "Поиск зависшей копии");
            return false;
        }

        if (killed.Count == 0)
            return false;

        Logger.Write("Завершены зависшие копии: " + string.Join(", ", killed));

        foreach (var id in killed)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                process.WaitForExit(3000);
            }
            catch
            {
                // Процесс уже завершился — это то, чего мы и хотели.
            }
        }

        return true;
    }

    /// <summary>
    /// Забирает мьютекс после того, как зависшая копия завершена. Свой прежний handle
    /// обязательно закрываем: пока он открыт, объект мьютекса жив, новый захват получает
    /// тот же самый объект, видит «создан не мной» и навсегда считает его занятым.
    /// </summary>
    private bool TryTakeOverMutex(out Mutex? mutex)
    {
        mutex = null;

        for (var attempt = 0; attempt < 10; attempt++)
        {
            _mutex?.Dispose();
            _mutex = null;

            var candidate = new Mutex(true, MutexName, out var created);
            if (created)
            {
                mutex = candidate;
                return true;
            }

            candidate.Dispose();
            Thread.Sleep(200);
        }

        return false;
    }

    /// <summary>Запуск с ключом --tray (так прописан автозапуск): окно не показываем.</summary>
    private static bool StartInTray(string[] args) =>
        args.Any(arg => string.Equals(arg, AutoStart.TrayArgument, StringComparison.OrdinalIgnoreCase));

    /// <summary>Разворачивает цепочку InnerException — WPF-ошибки полезны только целиком.</summary>
    private static string Describe(Exception exception)
    {
        var builder = new System.Text.StringBuilder();
        var current = exception;

        while (current is not null)
        {
            builder.AppendLine($"{current.GetType().Name}: {current.Message}");
            current = current.InnerException;
        }

        return builder.ToString();
    }

    private void OnEngineLog(string message)
    {
        // Движок пишет и с фонового потока (LayoutSwitcher проверяет раскладку в пуле,
        // перевод выделенного идёт на своей нити), а коллекция привязана к списку в окне:
        // WPF не даёт менять её из чужого потока и роняет приложение. Поэтому сначала
        // переадресуем запись на поток диспетчера — и только там пишем в лог и в список,
        // иначе каждая строка с фонового потока попадала бы в файл дважды.
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnEngineLog(message)));
            return;
        }

        Logger.Write("[engine] " + message);

        LogEntries.Add(message);
        while (LogEntries.Count > 200)
            LogEntries.RemoveAt(0);
    }

    public void ShowMainWindow()
    {
        if (_window is null) return;

        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;

        // Окно, поднятое из трея по событию второго запуска, Windows не всегда выводит
        // на передний план: короткий Topmost-толчок это лечит.
        _window.Topmost = true;
        _window.Activate();
        _window.Topmost = false;
        _window.Focus();
    }

    /// <summary>
    /// Человек исправил слово клавишей Pause. Каждое третье исправление — повод
    /// предложить запомнить пару: два раза подряд правит одно и то же, значит правило
    /// ему нужнее, чем ручная правка.
    ///
    /// Уведомление приходит с потока слушателя клавиатуры, поэтому сначала
    /// переадресуем на поток диспетчера: окна создаются только там.
    /// </summary>
    private void OnManualFix(ManualFix fix)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnManualFix(fix)));
            return;
        }

        if (!_settings.QuickAddOnEveryThirdFix) return;

        _fixesSinceQuickAdd++;
        if (_fixesSinceQuickAdd < 3) return;

        _fixesSinceQuickAdd = 0;
        ShowQuickFixWindow();
    }

    /// <summary>
    /// Показать окно быстрого добавления с последними исправлениями. Окно не забирает
    /// фокус — человек продолжает печатать; повторный показ просто поднимает открытое.
    /// </summary>
    public QuickFixWindow? ShowQuickFixWindow()
    {
        if (_engine is null) return null;

        if (_quickFixWindow is { IsVisible: true })
        {
            _quickFixWindow.Activate();
            return _quickFixWindow;
        }

        var fixes = _engine.RecentFixes.Reverse().Take(3).ToList();
        if (fixes.Count == 0) return null;

        _quickFixWindow = new QuickFixWindow(_engine, _settings, fixes);
        _quickFixWindow.Closed += (_, _) => _quickFixWindow = null;
        _quickFixWindow.Show();
        return _quickFixWindow;
    }

    /// <summary>Для теста: сколько исправлений накоплено с прошлого показа окна.</summary>
    public int FixesSinceQuickAdd => _fixesSinceQuickAdd;

    /// <summary>
    /// Новые горячие клавиши. Применяются сразу: движок читает список на каждом нажатии,
    /// поэтому перезапуск не нужен. В настройки пишем уже проверенный список.
    /// </summary>
    public void ApplyKeyBindings(IReadOnlyList<HotkeyBinding> bindings)
    {
        if (_engine is null) return;

        var normalized = Hotkeys.Normalize(bindings);
        _engine.KeyBindings = normalized;
        _settings.KeyBindings = normalized;
        _settings.Save();
    }

    /// <summary>
    /// Переносит текущее состояние движка в настройки и сохраняет на диск.
    /// Вызывается при каждом изменении исключений, чтобы они не терялись при падении.
    /// </summary>
    private void SaveSettingsFromEngine()
    {
        if (_engine is null) return;

        _settings.AutoConvert = _engine.AutoConvert;
        _settings.ExcludedProcesses = _engine.ExcludedProcesses.ToList();
        _settings.ExcludedWords = _engine.Exceptions.Words.ToList();
        _settings.ForcedWords = _engine.Forced.Pairs.ToList();
        _settings.Save();
    }

    public void ExitApplication()
    {
        Logger.Write("Exit requested");

        SaveSettingsFromEngine();

        _engine?.Dispose();
        _window?.ClosePermanently();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Logger.Write($"=== {Brand.Name} exit ===");

        // Штатный выход — единственный, после которого следующий запуск не будет
        // рассказывать про оборванный сеанс.
        _heartbeat?.Dispose();
        SessionGuard.End();

        _engine?.Dispose();
        _showRequest?.Dispose();
        _showAck?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
