using System.Windows;
using System.Windows.Controls;

namespace Ycuken;

/// <summary>
/// Инструкция «Как пользоваться» в отдельном окне: на вкладке «О программе»
/// ей тесно, а читают её не чаще, чем раз в месяц.
/// </summary>
public partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
    }

    /// <summary>Список действующих сочетаний — тот же, что в сводке на «Общих».</summary>
    public string HotkeySummary
    {
        get => HelpHotkeysText.Text;
        set => HelpHotkeysText.Text = value;
    }

    /// <summary>Настоящий путь к журналу: подсказка «где смотреть» бесполезна без пути.</summary>
    public string LogPath
    {
        get => HelpLogPathText.Text;
        set => HelpLogPathText.Text = value;
    }

    /// <summary>Для smoke-теста: все заголовки разделов, которые видит человек.</summary>
    public IReadOnlyList<string> SectionTitles =>
        Descendants(SectionsPanel)
            .OfType<TextBlock>()
            .Where(block => block.FontWeight == FontWeights.SemiBold)
            .Select(block => block.Text)
            .ToList();

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;

            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
