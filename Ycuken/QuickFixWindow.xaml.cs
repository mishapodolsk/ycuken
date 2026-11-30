using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ycuken.Core;

namespace Ycuken;

/// <summary>
/// Маленькое окно «запомнить исправление», которое появляется после третьего
/// ручного исправления клавишей Pause.
///
/// Зачем оно нужно. Автопереключение ошибается на редких словах, и человек правит
/// их руками. Открывать ради этого главное окно, искать вкладку и вписывать пару —
/// слишком долго, поэтому пары, которые человек только что показал, предлагаются
/// здесь же двумя кнопками. Окно не забирает фокус (ShowActivated="False"):
/// человек продолжает печатать, а окно ждёт, пока до него дойдут руки.
/// </summary>
public partial class QuickFixWindow : Window
{
    private readonly SwitcherEngine _engine;
    private readonly AppSettings? _settings;
    private readonly List<Row> _rows = new();
    private bool _syncing;

    public QuickFixWindow(SwitcherEngine engine, AppSettings? settings, IEnumerable<ManualFix> fixes)
    {
        InitializeComponent();

        _engine = engine;
        _settings = settings;

        _syncing = true;
        ShowAgainCheck.IsChecked = settings?.QuickAddOnEveryThirdFix ?? true;
        _syncing = false;

        foreach (var fix in fixes.Take(3))
            BuildRow(fix);

        if (_rows.Count == 0)
            Close();
    }

    /// <summary>Что предложено к запоминанию — для теста.</summary>
    public IReadOnlyList<string> FixTitles => _rows.Select(row => row.Title.Text).ToList();

    /// <summary>Сколько пар ещё не решено.</summary>
    public int PendingCount => _rows.Count(row => !row.Done);

    /// <summary>Для теста: запомнить пару как принудительную замену.</summary>
    public void AddAsForced(int index) => Apply(index, forced: true);

    /// <summary>Для теста: добавить слово в исключения.</summary>
    public void AddAsException(int index) => Apply(index, forced: false);

    /// <summary>Нажатие «всегда так» в строке.</summary>
    private void Apply(int index, bool forced)
    {
        if (index < 0 || index >= _rows.Count) return;

        var row = _rows[index];
        if (row.Done) return;

        if (forced)
            _engine.AddForcedPair(row.Fix.Typed, row.Fix.Fixed);
        else
            _engine.AddExcludedWord(row.Fix.Typed);

        row.Done = true;
        row.Title.Text = row.Fix.Typed + "  →  " + row.Fix.Fixed + "   ✓";
        row.ForcedButton.IsEnabled = false;
        row.ExceptionButton.IsEnabled = false;
        row.Title.Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
    }

    private void BuildRow(ManualFix fix)
    {
        var title = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Text = fix.Typed + "  →  " + fix.Fixed,
        };

        var forced = new Button
        {
            Content = "Всегда так",
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Печатать «" + fix.Fixed + "», когда набрано «" + fix.Typed + "»",
        };

        var exception = new Button
        {
            Content = "Не переключать",
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "«" + fix.Typed + "» оставить как есть",
        };

        var row = new Row(fix, title, forced, exception);
        var index = _rows.Count;

        forced.Click += (_, _) => Apply(index, forced: true);
        exception.Click += (_, _) => Apply(index, forced: false);

        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(title, 0);
        Grid.SetColumn(forced, 1);
        Grid.SetColumn(exception, 2);

        grid.Children.Add(title);
        grid.Children.Add(forced);
        grid.Children.Add(exception);

        FixList.Children.Add(grid);
        _rows.Add(row);
    }

    private void OnShowAgainChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        if (_settings is null) return;

        _settings.QuickAddOnEveryThirdFix = ShowAgainCheck.IsChecked == true;
        _settings.Save();
    }

    private void OnOpenMainClick(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
            app.ShowMainWindow();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private sealed record Row(ManualFix Fix, TextBlock Title, Button ForcedButton, Button ExceptionButton)
    {
        public bool Done { get; set; }
    }
}
