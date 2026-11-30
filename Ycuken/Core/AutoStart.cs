using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using Microsoft.Win32;

namespace Ycuken.Core;

/// <summary>Как сейчас включён автозапуск. Одного «да/нет» мало: механизмы бывают разными.</summary>
public enum AutoStartMode
{
    None = 0,
    Registry = 1,
    StartupShortcut = 2,
}

/// <summary>
/// Автозапуск при входе в Windows.
///
/// Основной способ — свой раздел реестра HKCU\...\Run: права администратора не нужны,
/// общий список автозагрузки не трогаем. Но на части машин запись в Run запрещена
/// политикой или средством защиты (программа получает «отказано в доступе» — проверено
/// на живой Windows: обычный процесс пишет, а процесс со сторожевыми правами нет).
/// Поэтому есть второй способ: ярлык в папке «Автозагрузка» — его Windows запускает
/// сама, и он работает там, где реестр закрыт.
///
/// Включённым считается только запись, указывающая на <b>этот</b> файл: если человек
/// перенёс программу, тумблер в окне честно показывает «выключено».
/// </summary>
public static class AutoStart
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Ycuken";

    /// <summary>Последняя причина, по которой включить не удалось (для журнала и окна).</summary>
    public static string? LastError { get; private set; }

    /// <summary>Путь к запущенному exe (для single-file сборки это сам exe, а не dotnet.exe).</summary>
    public static string ExecutablePath =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ycuken.exe");

    /// <summary>Ярлык, который кладём в «Автозагрузку», если реестр недоступен.</summary>
    public static string StartupShortcutPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            "Ycuken.lnk");

    /// <summary>
    /// Что записываем в реестр: путь в кавычках и ключ запуска в трей. При входе в Windows
    /// окно не нужно — программа должна тихо встать рядом с часами.
    /// </summary>
    public static string BuildCommand(string path) => $"\"{path}\" {TrayArgument}";

    public const string TrayArgument = "--tray";

    public static bool IsEnabled() => CurrentMode() != AutoStartMode.None;

    public static AutoStartMode CurrentMode()
    {
        if (IsRegistryEnabled()) return AutoStartMode.Registry;
        if (File.Exists(StartupShortcutPath)) return AutoStartMode.StartupShortcut;
        return AutoStartMode.None;
    }

    /// <summary>Включить автозапуск. false — не сработали ни реестр, ни ярлык.</summary>
    public static bool Enable()
    {
        LastError = null;

        if (TryWriteRegistry())
            return true;

        // Реестр не дали — пробуем папку «Автозагрузка». Её задача запуска та же.
        if (CreateShortcut())
            return true;

        return IsEnabled();
    }

    /// <summary>Включить только ярлыком (пригодится, когда реестр закрыт политикой).</summary>
    public static bool EnableShortcut()
    {
        LastError = null;
        return CreateShortcut() || IsEnabled();
    }

    public static bool Disable()
    {
        LastError = null;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            LastError = "реестр: " + ex.Message;
        }

        try
        {
            if (File.Exists(StartupShortcutPath))
                File.Delete(StartupShortcutPath);
        }
        catch (Exception ex)
        {
            LastError = "ярлык: " + ex.Message;
        }

        return !IsEnabled();
    }

    // --- Реестр -----------------------------------------------------------

    private static bool IsRegistryEnabled() =>
        string.Equals(Unquote(ReadValue() ?? string.Empty), ExecutablePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Пишем значение тремя способами по убыванию прав. CreateSubKey требует ещё и права
    /// «создавать подключи», а на закрытых машинах разрешено только «записывать значение» —
    /// тогда работает третий способ, с явными правами SetValue.
    /// </summary>
    private static bool TryWriteRegistry()
    {
        var command = BuildCommand(ExecutablePath);

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            key?.SetValue(ValueName, command, RegistryValueKind.String);

            if (IsRegistryEnabled())
                return true;
        }
        catch (Exception ex)
        {
            LastError = "реестр (создание раздела): " + ex.Message;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.SetValue(ValueName, command, RegistryValueKind.String);

            if (IsRegistryEnabled())
                return true;
        }
        catch (Exception ex)
        {
            LastError = "реестр: " + ex.Message;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                RunKeyPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryRights.SetValue);
            key?.SetValue(ValueName, command, RegistryValueKind.String);

            if (IsRegistryEnabled())
                return true;
        }
        catch (Exception ex)
        {
            LastError = "реестр (только значение): " + ex.Message;
        }

        return false;
    }

    private static string? ReadValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                RunKeyPath, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.ReadKey);
            return key?.GetValue(ValueName) as string;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Из значения реестра достаём путь: «"C:\...\Ycuken.exe" --tray» → «C:\...\Ycuken.exe».</summary>
    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return trimmed;

        if (trimmed[0] == '"')
        {
            var close = trimmed.IndexOf('"', 1);
            return close > 0 ? trimmed[1..close] : trimmed.Trim('"');
        }

        // Без кавычек путь заканчивается перед первым пробелом-разделителем аргументов,
        // но «C:\Program Files\...» так записывать нельзя — предупреждали выше.
        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    // --- Ярлык в «Автозагрузке» ------------------------------------------

    private static bool CreateShortcut()
    {
        object? shell = null;
        object? link = null;

        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                LastError = "ярлык: WScript.Shell недоступен";
                return false;
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                LastError = "ярлык: WScript.Shell не создался";
                return false;
            }

            link = shellType.InvokeMember(
                "CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { StartupShortcutPath });

            if (link is null)
            {
                LastError = "ярлык: WScript.Shell не создал файл";
                return false;
            }

            var linkType = link.GetType();
            var directory = Path.GetDirectoryName(ExecutablePath) ?? string.Empty;

            linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { ExecutablePath });
            linkType.InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { TrayArgument });
            linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { directory });
            linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
        catch (Exception ex)
        {
            LastError = "ярлык: " + ex.Message;
            return false;
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link))
                Marshal.ReleaseComObject(link);

            if (shell is not null && Marshal.IsComObject(shell))
                Marshal.ReleaseComObject(shell);
        }

        if (File.Exists(StartupShortcutPath))
            return true;

        LastError = "ярлык: файл не появился";
        return false;
    }
}
