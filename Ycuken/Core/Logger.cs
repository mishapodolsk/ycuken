using System.IO;

namespace Ycuken.Core;

/// <summary>Минимальный файловый лог для диагностики запуска и падений.</summary>
public static class Logger
{
    private static readonly object Gate = new();

    /// <summary>
    /// Каталог лога. По умолчанию %LOCALAPPDATA%\Ycuken; переменная окружения
    /// YCUKEN_LOG_DIR переопределяет его — нужно для проверки собранного exe,
    /// когда песочница не пускает в профиль пользователя.
    /// </summary>
    public static string LogPath
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("YCUKEN_LOG_DIR");
            var directory = string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ycuken")
                : custom;

            return Path.Combine(directory, "app.log");
        }
    }

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                var directory = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Логирование не должно ронять приложение.
        }
    }

    public static void Write(string message, string context) =>
        Write($"{context}: {message}");

    public static void Write(Exception exception, string context) =>
        Write($"{context}: {exception.GetType().Name}: {exception.Message}{Environment.NewLine}{exception.StackTrace}");
}
