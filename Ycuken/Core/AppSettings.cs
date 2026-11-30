using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ycuken.Core;

/// <summary>Настройки приложения (JSON в %APPDATA%\Ycuken\settings.json).</summary>
public sealed class AppSettings
{
    public bool AutoConvert { get; set; } = true;

    /// <summary>
    /// Короткий звук при переключении раскладки. По умолчанию включён.
    /// </summary>
    public bool SoundOn { get; set; } = true;

    /// <summary>
    /// Как звучит переключение: ключ из <see cref="SwitchSound.Presets"/>.
    /// Прежний вариант «пищит на 1175 Гц» заменён на набор пресетов, потому что
    /// вкус к звуку — дело личное. Старый файл настроек без этого поля читается
    /// как «Мягкий».
    /// </summary>
    public string SoundPreset { get; set; } = "soft";

    /// <summary>
    /// Подсказка про иконку в трее уже показана. Windows 11 прячет иконки новых программ
    /// в переполнение, поэтому один раз объясняем, где искать.
    /// </summary>
    public bool TrayHintShownOnce { get; set; }

    /// <summary>
    /// Программы, в которых переключение отключено.
    /// По умолчанию — менеджеры паролей.
    /// </summary>
    public List<string> ExcludedProcesses { get; set; } = new()
    {
        "KeePass",
        "KeePassXC",
        "1Password",
        "Bitwarden",
        "LastPass",
        "RoboForm",
        "NordPass",
        "Dashlane",
    };

    /// <summary>
    /// Слова, которые не переключаем (в том виде, в каком их набирают).
    /// Часть добавляется руками, часть — автоматически по повторным отменам автоправки.
    /// </summary>
    public List<string> ExcludedWords { get; set; } = new();

    /// <summary>
    /// Принудительные замены: набрали <see cref="ForcedPair.Typed"/> — печатаем
    /// <see cref="ForcedPair.Target"/>, не спрашивая подсказку.
    /// </summary>
    public List<ForcedPair> ForcedWords { get; set; } = new();

    /// <summary>
    /// Горячие клавиши. Пустой или испорченный список не остаётся пустым:
    /// <see cref="Hotkeys.Normalize"/> дополняет его умолчаниями, чтобы после правки
    /// файла руками у человека не пропали все клавиши сразу.
    /// </summary>
    public List<HotkeyBinding> KeyBindings { get; set; } = Hotkeys.Defaults();

    /// <summary>
    /// Показывать окно быстрого добавления после каждого третьего исправления
    /// клавишей Pause. Отключается, если окно мешает.
    /// </summary>
    public bool QuickAddOnEveryThirdFix { get; set; } = true;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static string FilePath
    {
        get
        {
            // Сквозной тест (Tools/TypeProbe) не должен трогать настоящие настройки
            // пользователя: он подсовывает свой каталог.
            var overrideDir = Environment.GetEnvironmentVariable("YCUKEN_CONFIG_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir))
                return Path.Combine(overrideDir, "settings.json");

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Ycuken",
                "settings.json");
        }
    }

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();

            var json = File.ReadAllText(FilePath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            settings.KeyBindings = Hotkeys.Normalize(settings.KeyBindings);
            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // Конфиг не критичен для работы.
        }
    }
}
