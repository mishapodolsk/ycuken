using System.Runtime.InteropServices;
using Ycuken.Interop;

namespace Ycuken.Input;

public readonly record struct RawKeyEventArgs(uint VkCode, uint ScanCode, bool IsDown);

/// <summary>Обработчик возвращает true, чтобы «проглотить» клавишу.</summary>
public delegate bool RawKeyEventHandler(RawKeyEventArgs e);

/// <summary>
/// Системный слушатель клавиатуры (WH_KEYBOARD_LL): отдаёт нажатия из любого приложения.
/// Ставится на потоке с циклом сообщений (главный поток WPF).
/// </summary>
public sealed class KeyboardListener : IDisposable
{
    /// <summary>
    /// Обычно события, эмулированные SendInput, слушатель игнорирует: иначе инструмент ловил бы
    /// свой же вывод. YCUKEN_TEST_INPUT=1 включает обработку чужих эмулированных нажатий,
    /// чтобы сквозной тест (Tools/TypeProbe) мог напечатать текст за пользователя.
    /// Свои события (с меткой dwExtraInfo) отбрасываются в любом режиме.
    /// </summary>
    private static readonly bool AcceptInjected =
        Environment.GetEnvironmentVariable("YCUKEN_TEST_INPUT") == "1";

    private NativeMethods.LowLevelKeyboardProc? _proc;
    private IntPtr _handle = IntPtr.Zero;
    private bool _disposed;

    public event RawKeyEventHandler? KeyEvent;

    public bool IsListening => _handle != IntPtr.Zero;

    public void Start()
    {
        if (_handle != IntPtr.Zero) return;

        // Держим делегат в поле, иначе GC соберёт его и слушатель перестанет работать.
        _proc = Callback;
        var module = NativeMethods.GetModuleHandle(null);
        _handle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc, module, 0);

        if (_handle == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"Не удалось запустить службу клавиатуры (WinAPI error {err}).");
        }
    }

    public void Stop()
    {
        if (_handle == IntPtr.Zero) return;
        NativeMethods.UnhookWindowsHookEx(_handle);
        _handle = IntPtr.Zero;
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _handle != IntPtr.Zero)
        {
            var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

            // Свои же эмулированные события игнорируем полностью: их метка в dwExtraInfo.
            var isOwn = info.dwExtraInfo == NativeMethods.InjectedMark;
            var isInjected = (info.flags & NativeMethods.LLKHF_INJECTED) != 0;

            if (!isOwn && (!isInjected || AcceptInjected))
            {
                var msg = wParam.ToInt32();
                var isDown = msg is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN;
                var isUp = msg is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    var handler = KeyEvent;
                    if (handler != null)
                    {
                        try
                        {
                            if (handler(new RawKeyEventArgs(info.vkCode, info.scanCode, isDown)))
                                return (IntPtr)1;
                        }
                        catch
                        {
                            // Никогда не даём исключению уйти в системный слушатель.
                        }
                    }
                }
            }
        }

        return NativeMethods.CallNextHookEx(_handle, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }
}
