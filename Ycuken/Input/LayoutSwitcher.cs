using System.Runtime.InteropServices;
using Ycuken.Interop;

namespace Ycuken.Input;

/// <summary>
/// Переключение раскладки активного окна.
///
/// Штатный способ — послать окну WM_INPUTLANGCHANGEREQUEST. Его понимает большинство
/// программ, но не все: часть приложений (игровые движки, Chromium/Electron-сборки,
/// Qt-приложения вроде Telegram) игнорируют сообщение, отправленное <b>верхнему</b>
/// окну, и тогда текст исправляется, а раскладка остаётся прежней — ровно то, на что
/// жалуются как «не переключает клавиатуру».
///
/// Поэтому сообщение отправляется <b>окну с фокусом</b> (GetGUIThreadInfo → hwndFocus):
/// у таких приложений это дочернее окно рендера, и именно оно принимает смену раскладки.
/// Верхнее окно получает копию сообщения как запасной путь. После отправки отдельный
/// поток проверяет фактическую раскладку нити окна и, если она не изменилась, добивает
/// вторым способом: AttachThreadInput к нити окна + ActivateKeyboardLayout.
/// </summary>
internal static class LayoutSwitcher
{
    private const int MaxAttempts = 3;
    private const int CheckDelayMs = 90;

    /// <summary>Куда писать диагностику.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>Раскладка, которая сейчас у активного окна (или 0, если окна нет).</summary>
    public static IntPtr CurrentForegroundLayout()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return IntPtr.Zero;

        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        return thread == 0 ? IntPtr.Zero : NativeMethods.GetKeyboardLayout(thread);
    }

    /// <summary>
    /// Окно с фокусом внутри активного окна. У Chromium/Electron/Qt это дочернее окно
    /// рендера, и именно оно принимает WM_INPUTLANGCHANGEREQUEST; верхнее окно сообщение
    /// молча игнорирует. Если узнать не удалось — возвращаем само окно.
    /// </summary>
    public static IntPtr FocusedWindowOf(IntPtr hwnd)
    {
        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        if (thread == 0) return hwnd;

        var info = new NativeMethods.GUITHREADINFO
        {
            cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>(),
        };

        if (!NativeMethods.GetGUIThreadInfo(thread, ref info)) return hwnd;
        return info.hwndFocus == IntPtr.Zero ? hwnd : info.hwndFocus;
    }

    /// <summary>Переключить раскладку активного окна. Не блокирует поток ввода.</summary>
    public static void SwitchForeground(IntPtr hkl)
    {
        if (hkl == IntPtr.Zero) return;

        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;

        var focus = FocusedWindowOf(hwnd);

        // Основная цель — окно с фокусом. Верхнему окну отправляем копию: часть программ
        // обрабатывает сообщение именно на кадре, а не на дочернем окне.
        NativeMethods.PostMessage(focus, NativeMethods.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
        if (focus != hwnd)
            NativeMethods.PostMessage(hwnd, NativeMethods.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Verify(hwnd, focus, hkl);
            }
            catch (Exception ex)
            {
                Log?.Invoke("Сбой проверки раскладки: " + ex.Message);
            }
        });
    }

    private static void Verify(IntPtr hwnd, IntPtr focus, IntPtr hkl)
    {
        // Нить без очереди сообщений нельзя присоединить через AttachThreadInput.
        NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, 0);

        var thread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
        if (thread == 0) return;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            Thread.Sleep(CheckDelayMs);

            if (NativeMethods.GetKeyboardLayout(thread) == hkl)
            {
                if (attempt > 1)
                    Log?.Invoke($"Раскладка переключилась со {attempt}-й попытки.");
                return;
            }

            ForceWithThreadInput(focus, thread, hkl);

            Thread.Sleep(CheckDelayMs / 2);
            if (NativeMethods.GetKeyboardLayout(thread) == hkl)
            {
                Log?.Invoke("Раскладка переключена обходным способом (окно игнорирует WM_INPUTLANGCHANGEREQUEST).");
                return;
            }
        }

        Log?.Invoke("Раскладку активного окна переключить не удалось.");
    }

    private static void ForceWithThreadInput(IntPtr focus, uint targetThread, IntPtr hkl)
    {
        var ownThread = NativeMethods.GetCurrentThreadId();

        // Повторное сообщение с той же раскладкой часто срабатывает после первого касания.
        NativeMethods.PostMessage(focus, NativeMethods.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);

        var attached = ownThread != targetThread
                       && NativeMethods.AttachThreadInput(ownThread, targetThread, true);
        try
        {
            NativeMethods.ActivateKeyboardLayout(hkl, 0);
        }
        finally
        {
            if (attached) NativeMethods.AttachThreadInput(ownThread, targetThread, false);
        }
    }
}
