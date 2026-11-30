using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ycuken;
using Ycuken.Core;

namespace UiShots;

/// <summary>
/// Снимает вкладки окна и инструкцию в PNG: нужен, чтобы глазами проверить вёрстку
/// (прокрутка, отступы, обрезанный текст) до сборки релиза.
/// </summary>
internal static class Program
{
    private static string _outDir = string.Empty;

    [STAThread]
    private static int Main(string[] args)
    {
        _outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "yc-shots");
        Directory.CreateDirectory(_outDir);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Ycuken;component/Styles.xaml", UriKind.Absolute),
        });

        SwitchSound.Enabled = false;

        var log = new ObservableCollection<string>();
        var engine = new SwitcherEngine();
        engine.Log += message => log.Add(message);

        // Немного живого текста, чтобы списки не выглядели пустыми.
        engine.AddExcludedWord("ру");
        engine.AddExcludedWord("ге");
        engine.AddExcludedWord("nvidia");
        engine.AddExcludedWord("vsync");
        engine.AddExcludedProcess("keepass");
        engine.AddExcludedProcess("notepad");
        engine.AddForcedPair("z", "я");
        engine.AddForcedPair("ghbdtn", "привет");

        MainWindow? window = null;
        try
        {
            window = new MainWindow(engine, log);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = 0;
            window.Top = 0;
            // Окно чуть больше снимка: рамка отнимает 16 по ширине и 39 по высоте.
            window.Width = 636;
            window.Height = 739;
            window.Show();
        }
        catch (Exception ex)
        {
            Console.WriteLine("ОКНО НЕ СОЗДАНО: " + ex);
            return 1;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();

            try
            {
                for (var index = 0; index < window.TabsCount; index++)
                {
                    window.SelectTab(index);
                    Pump(window);
                    Shoot(window, $"tab{index}-top");

                    var page = FindPageScroll(window);
                    if (page is null)
                    {
                        Console.WriteLine($"tab{index}: прокрутки нет");
                        continue;
                    }

                    Console.WriteLine($"tab{index}: viewport={page.ViewportHeight:F0} extent={page.ExtentHeight:F0} " +
                                      $"bar={page.ComputedVerticalScrollBarVisibility}");

                    page.ScrollToEnd();
                    Pump(window);
                    Shoot(window, $"tab{index}-bottom");
                    page.ScrollToHome();

                    // Словари теперь вторая половина вкладки «Настройки» — снимаем и её.
                    if (index == 1)
                    {
                        window.ScrollToDictionaries();
                        Pump(window);
                        Shoot(window, "tab1-dict");
                        page.ScrollToHome();
                    }
                }

                // Инструкция — отдельное окно.
                var help = window.OpenHelp();
                Pump(window);
                help.UpdateLayout();
                ExplainLayout(help, "help");
                Shoot(help, "help-top");
                var helpScroll = FindDescendant<ScrollViewer>(help);
                if (helpScroll is not null)
                {
                    helpScroll.ScrollToEnd();
                    Pump(help);
                    Shoot(help, "help-bottom");
                }

                help.Close();

                // Окно быстрого добавления: пара «что набрали → что получилось» и две кнопки.
                var quickEngine = new SwitcherEngine();
                var fixes = new[]
                {
                    new ManualFix("руддщ", "hello", false, DateTime.Now),
                    new ManualFix("зкщоусе", "project", false, DateTime.Now),
                };
                var quick = new QuickFixWindow(quickEngine, null, fixes);
                quick.WindowStartupLocation = WindowStartupLocation.Manual;
                quick.Left = 0;
                quick.Top = 0;
                quick.Show();
                Pump(quick);
                quick.UpdateLayout();
                Shoot(quick, "quick");
                quick.Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine("СБОЙ СНИМКА: " + ex);
            }
            finally
            {
                window.ClosePermanently();
                app.Shutdown();
            }
        };
        timer.Start();

        app.Run();
        Console.WriteLine("снимки: " + _outDir);
        return 0;
    }

    /// <summary>Отдать диспетчеру очередь без засыпания: обновления вёрстки должны дойти.</summary>
    private static void Pump(DispatcherObject anchor) =>
        anchor.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private static void Shoot(Window window, string name)
    {
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();

        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        if (width <= 0 || height <= 0) return;

        // Через VisualBrush: RenderTargetBitmap.Render(visual) у окна смещает картинку
        // на высоту заголовка, и низ снимка оказывается обрезан.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, width, height));

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var stream = File.Create(Path.Combine(_outDir, name + ".png"));
        encoder.Save(stream);
        Console.WriteLine($"{name}: {width}x{height}");
    }

    /// <summary>Диагностика вёрстки: кто сколько занимает и не вылезает ли за край окна.</summary>
    private static void ExplainLayout(Window window, string label)
    {
        if (window.Content is not FrameworkElement root) return;

        Console.WriteLine($"{label}: content {root.ActualWidth:F0}x{root.ActualHeight:F0} " +
                          $"desired {root.DesiredSize.Width:F0}x{root.DesiredSize.Height:F0}");

        if (root is not Panel panel) return;

        for (var i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i] is not FrameworkElement child) continue;

            var bottom = child.TransformToAncestor(root).Transform(new Point(0, child.ActualHeight)).Y;
            Console.WriteLine($"  {label}.{i} {child.GetType().Name} " +
                              $"h={child.ActualHeight:F0} bottom={bottom:F0} " +
                              $"{(bottom > root.ActualHeight + 0.5 ? "ЗА КРАЕМ" : "ok")}");
        }
    }

    /// <summary>Прокрутка страницы вкладки — самый большой ScrollViewer в её содержимом.</summary>
    private static ScrollViewer? FindPageScroll(MainWindow window)
    {
        var tabs = FindDescendant<TabControl>(window);
        if (tabs is null) return null;

        return All<ScrollViewer>(tabs)
            .OrderByDescending(scroll => scroll.ViewportHeight)
            .FirstOrDefault();
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject =>
        root is null ? null : All<T>(root).FirstOrDefault();

    /// <summary>Все потомки нужного типа: страницу ищем по размеру, а не по порядку.</summary>
    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;

            foreach (var nested in All<T>(child))
                yield return nested;
        }
    }
}
