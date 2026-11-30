using System.Runtime.InteropServices;
using System.Text;
using Ycuken.Interop;

namespace Ycuken.Input;

/// <summary>Эмуляция ввода: backspace, Unicode-текст, служебные клавиши, смена раскладки.</summary>
public static class TextSender
{
    public static void SendBackspaces(int count)
    {
        if (count <= 0) return;

        var inputs = new NativeMethods.INPUT[count * 2];
        for (var i = 0; i < count; i++)
        {
            inputs[i * 2] = MakeVirtualKey(NativeMethods.VK_BACK, up: false);
            inputs[i * 2 + 1] = MakeVirtualKey(NativeMethods.VK_BACK, up: true);
        }
        Send(inputs);
    }

    /// <summary>Ввод строки как Unicode-символов (не зависит от текущей раскладки).</summary>
    public static void SendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        var inputs = new NativeMethods.INPUT[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            inputs[i * 2] = MakeUnicode(text[i], up: false);
            inputs[i * 2 + 1] = MakeUnicode(text[i], up: true);
        }
        Send(inputs);
    }

    public static void SendVirtualKey(uint vk)
    {
        var inputs = new[]
        {
            MakeVirtualKey(vk, up: false),
            MakeVirtualKey(vk, up: true),
        };
        Send(inputs);
    }

    /// <summary>Ctrl + клавиша (Ctrl+C, Ctrl+V) — одно нажатие с настоящим модификатором.</summary>
    public static void SendControl(uint vk)
    {
        var inputs = new[]
        {
            MakeVirtualKey(NativeMethods.VK_CONTROL, up: false),
            MakeVirtualKey(vk, up: false),
            MakeVirtualKey(vk, up: true),
            MakeVirtualKey(NativeMethods.VK_CONTROL, up: true),
        };
        Send(inputs);
    }

    /// <summary>Переключить раскладку активного окна (WM_INPUTLANGCHANGEREQUEST).</summary>
    public static bool SwitchLayout(IntPtr hkl)
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hkl == IntPtr.Zero) return false;

        return NativeMethods.PostMessage(hwnd, NativeMethods.WM_INPUTLANGCHANGEREQUEST,
            IntPtr.Zero, hkl);
    }

    private static NativeMethods.INPUT MakeUnicode(char c, bool up) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.INPUTUNION
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = 0,
                wScan = c,
                dwFlags = NativeMethods.KEYEVENTF_UNICODE | (up ? NativeMethods.KEYEVENTF_KEYUP : 0u),
                time = 0,
                dwExtraInfo = NativeMethods.InjectedMark,
            },
        },
    };

    private static NativeMethods.INPUT MakeVirtualKey(uint vk, bool up) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.INPUTUNION
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = 0,
                dwFlags = up ? NativeMethods.KEYEVENTF_KEYUP : 0u,
                time = 0,
                dwExtraInfo = NativeMethods.InjectedMark,
            },
        },
    };

    private static void Send(NativeMethods.INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        var size = Marshal.SizeOf<NativeMethods.INPUT>();
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, size);
        _ = sent;
    }

    public static string DescribeLayout(IntPtr hkl)
    {
        if (hkl == IntPtr.Zero) return "нет";
        var lang = (ushort)(hkl.ToInt64() & 0xFFFF);
        return lang switch
        {
            NativeMethods.LANG_RUSSIAN => "RU",
            NativeMethods.LANG_ENGLISH_US => "EN",
            _ => $"0x{lang:X4}",
        };
    }

    // Заглушка для отладки размера структуры INPUT.
    public static int InputStructSize => Marshal.SizeOf<NativeMethods.INPUT>();
}
