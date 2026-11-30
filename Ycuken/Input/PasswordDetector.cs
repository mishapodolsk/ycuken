using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Ycuken.Interop;

namespace Ycuken.Input;

/// <summary>
/// Определяет, находится ли фокус в поле ввода пароля.
/// Win32-поля проверяются мгновенно (стиль ES_PASSWORD), современные
/// приложения и браузеры — через UI Automation в фоне (без блокировки ввода).
/// </summary>
public sealed class PasswordDetector : IDisposable
{
    private readonly Timer _timer;
    private volatile bool _uiaReportsPassword;
    private int _refreshing;

    public PasswordDetector()
    {
        _timer = new Timer(_ => RefreshUia(), null, 0, 700);
    }

    /// <summary>Быстрая проверка: дешёвый Win32-путь + кэш UI Automation.</summary>
    public bool IsPasswordFieldFocused()
    {
        if (IsWin32PasswordField()) return true;
        return _uiaReportsPassword;
    }

    private static bool IsWin32PasswordField()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return false;

        var threadId = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        var info = new NativeMethods.GUITHREADINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
        };

        if (!NativeMethods.GetGUIThreadInfo(threadId, ref info)) return false;

        var focus = info.hwndFocus;
        if (focus == IntPtr.Zero) return false;

        var className = new StringBuilder(64);
        if (NativeMethods.GetClassName(focus, className, className.Capacity) == 0) return false;

        // Классические Edit-контролы (Win32/WinForms/диалоги).
        var cls = className.ToString();
        if (!cls.Contains("Edit", StringComparison.OrdinalIgnoreCase)) return false;

        var style = NativeMethods.GetWindowLongPtr(focus, NativeMethods.GWL_STYLE).ToInt64();
        return (style & NativeMethods.ES_PASSWORD) != 0;
    }

    private void RefreshUia()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return;

        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null)
            {
                _uiaReportsPassword = false;
                return;
            }

            var value = element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty);
            _uiaReportsPassword = value is bool isPassword && isPassword;
        }
        catch
        {
            _uiaReportsPassword = false;
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    public void Dispose() => _timer.Dispose();
}
