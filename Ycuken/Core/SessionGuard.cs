using System.Globalization;
using System.IO;

namespace Ycuken.Core;

/// <summary>
/// Метка «я жив» для программы, которая живёт в трее.
///
/// Самый неприятный вид поломки — «программа исчезла из трея, и никаких сообщений».
/// Спросить уже некого: процесса нет, окна нет, в журнале только старые строки. Поэтому
/// каждый запуск оставляет в каталоге лога маленький файл с тремя отметками: старт,
/// последний признак жизни и штатный выход. Если выхода нет, следующий запуск честно
/// скажет в журнале, когда прошлый сеанс оборвался.
/// </summary>
public static class SessionGuard
{
    private const string FileName = "session.txt";

    private static readonly object Gate = new();
    private static DateTime _started;

    public static string StatePath =>
        Path.Combine(Path.GetDirectoryName(Logger.LogPath) ?? ".", FileName);

    /// <summary>
    /// Начать новый сеанс. Возвращает предупреждение о прошлом запуске или null,
    /// если прошлый запуск завершился штатно.
    /// </summary>
    public static string? Begin()
    {
        lock (Gate)
        {
            _started = DateTime.Now;

            string? warning = null;

            try
            {
                if (File.Exists(StatePath))
                {
                    var previous = Parse(File.ReadAllLines(StatePath));
                    warning = DescribePrevious(previous);
                }
            }
            catch
            {
                // Битый файл — не повод не запускаться.
            }

            Write(_started, _started, null);
            return warning;
        }
    }

    /// <summary>Отметить, что программа жива. Вызывается по таймеру.</summary>
    public static void Beat()
    {
        lock (Gate)
        {
            if (_started == default) return;
            Write(_started, DateTime.Now, null);
        }
    }

    /// <summary>Штатный выход: следующий запуск не должен считать это падением.</summary>
    public static void End()
    {
        lock (Gate)
        {
            if (_started == default) return;
            Write(_started, DateTime.Now, DateTime.Now);
            _started = default;
        }
    }

    private static string? DescribePrevious((DateTime Start, DateTime Beat, DateTime? Exit) previous)
    {
        if (previous.Start == default) return null;
        if (previous.Exit is not null) return null;

        // Отметка жизни может быть чуть раньше старта, если файл остался от прошлой версии.
        var last = previous.Beat > previous.Start ? previous.Beat : previous.Start;
        var lived = last - previous.Start;
        var alive = lived.TotalMinutes >= 1
            ? $"проработал {FormatSpan(lived)}"
            : "проработал меньше минуты";

        return $"Прошлый запуск ({previous.Start:dd.MM HH:mm}) оборвался: штатного выхода не было, " +
               $"{alive}, последняя отметка {last:HH:mm:ss}. " +
               "Подробности — в файле app.log рядом.";
    }

    private static string FormatSpan(TimeSpan span)
    {
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours} ч {span.Minutes} мин";
        return $"{Math.Max(1, (int)span.TotalMinutes)} мин";
    }

    private static void Write(DateTime start, DateTime beat, DateTime? exit)
    {
        try
        {
            var directory = Path.GetDirectoryName(StatePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var lines = new[]
            {
                "start=" + start.ToString("O", CultureInfo.InvariantCulture),
                "beat=" + beat.ToString("O", CultureInfo.InvariantCulture),
                "exit=" + (exit is null ? string.Empty : exit.Value.ToString("O", CultureInfo.InvariantCulture)),
            };

            File.WriteAllLines(StatePath, lines);
        }
        catch
        {
            // Диагностика не должна мешать работе.
        }
    }

    private static (DateTime Start, DateTime Beat, DateTime? Exit) Parse(string[] lines)
    {
        var start = default(DateTime);
        var beat = default(DateTime);
        DateTime? exit = null;

        foreach (var line in lines)
        {
            var separator = line.IndexOf('=');
            if (separator <= 0) continue;

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (value.Length == 0) continue;

            if (!DateTime.TryParse(value, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var parsed))
                continue;

            switch (key)
            {
                case "start": start = parsed; break;
                case "beat": beat = parsed; break;
                case "exit": exit = parsed; break;
            }
        }

        return (start, beat, exit);
    }
}
