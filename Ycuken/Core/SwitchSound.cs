using System.Collections.Concurrent;
using System.IO;
using System.Media;
using System.Text;

namespace Ycuken.Core;

/// <summary>
/// Короткий звук переключения раскладки. Синтезируется на лету в память (PCM WAV),
/// поэтому внешних файлов нет и автономный exe остаётся одним файлом. Воспроизведение
/// идёт в собственном потоке SoundPlayer и не тормозит системный слушатель клавиатуры.
///
/// Громкий чистый синус на 1175 Гц звучит как писк — прежний вариант именно так и
/// воспринимался. Здесь звук собран иначе: ниспадающий тон с мягкой атакой, тёплым
/// вторым обертоном и коротким «касанием» шума. Длительность, спад и тембр задаются
/// пресетом, а не константами, поэтому оттенок можно менять без правок кода.
/// </summary>
public static class SwitchSound
{
    private const int SampleRate = 44100;

    /// <summary>Пресет: как звучит переключение и из чего он собирается.</summary>
    public sealed class PresetInfo
    {
        /// <summary>Стабильный ключ для настроек — не переводить.</summary>
        public required string Id { get; init; }

        /// <summary>Название в окне настроек.</summary>
        public required string Title { get; init; }

        /// <summary>Частота в начале (Гц).</summary>
        internal double StartHz { get; init; }

        /// <summary>Частота, к которой тон съезжает (Гц).</summary>
        internal double EndHz { get; init; }

        /// <summary>Постоянная времени скольжения тона, с. Меньше — резче.</summary>
        internal double GlideTau { get; init; } = 0.02;

        /// <summary>Постоянная времени затухания, с. Больше — длиннее.</summary>
        internal double DecayTau { get; init; } = 0.03;

        /// <summary>Полная длительность, с.</summary>
        internal double Duration { get; init; } = 0.1;

        /// <summary>Амплитуды обертонов: [0] — основной тон, дальше 2-й, 3-й и т.д.</summary>
        internal double[] Partials { get; init; } = new[] { 1.0 };

        /// <summary>Насколько быстрее затухают верхние обертоны (0 — одинаково).</summary>
        internal double PartialDecay { get; init; }

        /// <summary>Уровень шумового «касания» на атаке, 0 — без него.</summary>
        internal double Click { get; init; }

        /// <summary>Целевая громкость (RMS, доля полной шкалы): тише писка, но отчётливо слышно.</summary>
        internal double Level { get; init; } = 0.10;

        /// <summary>Длительность атаки, с: без неё на старте слышен щелчок.</summary>
        internal double Attack { get; init; } = 0.0025;
    }

    /// <summary>Мягкий ниспадающий тон — по умолчанию. Похоже на нажатие клавиши, а не на писк.</summary>
    public static readonly PresetInfo Soft = new()
    {
        Id = "soft",
        Title = "Мягкий",
        StartHz = 760,
        EndHz = 480,
        GlideTau = 0.020,
        DecayTau = 0.028,
        Duration = 0.105,
        Partials = new[] { 1.0, 0.16 },
        PartialDecay = 0.6,
        Click = 0.16,
        Level = 0.115,
        Attack = 0.003,
    };

    /// <summary>Приглушённый деревянный щелчок: самый незаметный вариант.</summary>
    public static readonly PresetInfo Tick = new()
    {
        Id = "tick",
        Title = "Тихий тик",
        StartHz = 640,
        EndHz = 620,
        GlideTau = 0.012,
        DecayTau = 0.011,
        Duration = 0.050,
        Partials = new[] { 1.0, 0.25 },
        PartialDecay = 0.8,
        Click = 0.5,
        Level = 0.100,
        Attack = 0.0015,
    };

    /// <summary>Короткий «динь»: заметно длиннее остальных, для тех, кому нужен явный сигнал.</summary>
    public static readonly PresetInfo Bell = new()
    {
        Id = "bell",
        Title = "Колокольчик",
        StartHz = 1046.5,
        EndHz = 1046.5,
        GlideTau = 0.050,
        DecayTau = 0.070,
        Duration = 0.240,
        Partials = new[] { 1.0, 0.30, 0.10 },
        PartialDecay = 0.9,
        Click = 0.02,
        Level = 0.090,
        Attack = 0.004,
    };

    /// <summary>Щипок струны: тёплый, с богатыми обертонами и быстрым верхом.</summary>
    public static readonly PresetInfo Pluck = new()
    {
        Id = "pluck",
        Title = "Щипок",
        StartHz = 392,
        EndHz = 392,
        GlideTau = 0.050,
        DecayTau = 0.050,
        Duration = 0.180,
        Partials = new[] { 1.0, 0.45, 0.22, 0.11, 0.06 },
        PartialDecay = 1.1,
        Click = 0.08,
        Level = 0.100,
        Attack = 0.002,
    };

    /// <summary>Все пресеты в порядке показа в настройках.</summary>
    public static readonly PresetInfo[] Presets = { Soft, Tick, Bell, Pluck };

    private static readonly ConcurrentDictionary<string, byte[]> Cache = new();
    private static readonly AutoResetEvent Signal = new(false);
    private static PresetInfo _preset = Soft;
    private static int _pending;
    private static bool _playFailureLogged;

    static SwitchSound()
    {
        // Один поток на все звуки: нажатия идут пачками, и наложение двух «динь»
        // сливается в кашу. Очередь из одного элемента склеивает частые переключения.
        try
        {
            var thread = new Thread(Pump) { IsBackground = true, Name = "Ycuken.Sound" };
            thread.Start();
        }
        catch
        {
            // Не смогли поднять поток — останется тишина, это не повод падать.
        }
    }

    /// <summary>Включать ли звук (настройка «Звук при переключении раскладки»).</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Текущий пресет. Незнакомый Id оставляет прежний — настройки не должны ломать звук.</summary>
    public static PresetInfo Preset
    {
        get => _preset;
        set
        {
            if (value is not null) _preset = value;
        }
    }

    /// <summary>Найти пресет по ключу из настроек. null — если ключ незнакомый.</summary>
    public static PresetInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        foreach (var preset in Presets)
        {
            if (string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase))
                return preset;
        }

        return null;
    }

    /// <summary>Выбрать пресет по ключу; незнакомый или пустой ключ ничего не меняет.</summary>
    public static void SetPreset(string? id)
    {
        var found = Find(id);
        if (found is not null) _preset = found;
    }

    /// <summary>Воспроизвести звук переключения. Без аудиоустройства молча игнорируется.</summary>
    public static void Play()
    {
        if (!Enabled) return;
        Enqueue();
    }

    /// <summary>Проиграть текущий пресет даже при выключенном звуке: так работает «Прослушать».</summary>
    public static void Preview() => Enqueue();

    private static void Enqueue()
    {
        Interlocked.Exchange(ref _pending, 1);

        try
        {
            Signal.Set();
        }
        catch
        {
            // Событие уже закрыто при выходе из процесса — звук больше не нужен.
        }
    }

    private static void Pump()
    {
        while (true)
        {
            try
            {
                Signal.WaitOne();
            }
            catch
            {
                return;
            }

            // Пока шёл предыдущий звук, нажатий могло быть несколько: играем один раз.
            if (Interlocked.Exchange(ref _pending, 0) == 0) continue;

            var preset = _preset;

            try
            {
                using var stream = new MemoryStream(WavBytes(preset), writable: false);
                using var player = new SoundPlayer(stream);
                player.PlaySync();
            }
            catch (Exception ex)
            {
                // Нет устройства или отказ waveOut: звук не критичен, но «почему тихо»
                // должно быть видно в журнале, иначе это выглядит как поломка настройки.
                // Пишем один раз за запуск, чтобы не залить лог.
                if (!_playFailureLogged)
                {
                    _playFailureLogged = true;
                    Logger.Write(ex, "SwitchSound");
                }
            }
        }
    }

    private static byte[] WavBytes(PresetInfo preset) =>
        Cache.GetOrAdd(preset.Id, _ => BuildWav(preset));

    /// <summary>Собрать WAV текущего пресета. Доступен тестам: они проверяют заголовок и размер данных.</summary>
    internal static byte[] BuildWav() => BuildWav(_preset);

    /// <summary>Собрать WAV выбранного пресета по ключу; незнакомый ключ — пресет по умолчанию.</summary>
    internal static byte[] BuildWav(string presetId) => BuildWav(Find(presetId) ?? Soft);

    /// <summary>Синтез одного пресета в WAV (22050 Гц не хватало: верхний обертон «щипка» звенел).</summary>
    internal static byte[] BuildWav(PresetInfo preset)
    {
        var duration = Math.Max(0.01, preset.Duration);
        var sampleCount = (int)Math.Round(SampleRate * duration);
        var samples = new double[sampleCount];

        // Шум касания детерминированный: один и тот же файл при каждом запуске,
        // иначе кэш и тесты видели бы разный звук.
        var random = new Random(20260101);

        // Приглушение шума однополюсным фильтром ~2.8 кГц: без него «касание» шипит.
        var noiseCoeff = 1 - Math.Exp(-2 * Math.PI * 2800.0 / SampleRate);
        var noiseState = 0.0;

        var phase = 0.0;
        for (var i = 0; i < sampleCount; i++)
        {
            var t = (double)i / SampleRate;

            // Атака приподнятым косинусом: резкий старт синуса слышен отдельным щелчком.
            var attack = preset.Attack <= 0 ? 1.0 : Math.Min(1.0, t / preset.Attack);
            attack = 0.5 - 0.5 * Math.Cos(Math.PI * attack);

            // Спад в конце: обрыв звука на середине тоже слышен щелчком.
            var release = Math.Clamp((duration - t) / 0.008, 0.0, 1.0);

            var value = 0.0;
            for (var n = 0; n < preset.Partials.Length; n++)
            {
                var partial = preset.Partials[n];
                if (partial <= 0) continue;

                var decay = Math.Exp(-t * (1.0 + n * preset.PartialDecay) / preset.DecayTau);
                value += partial * decay * Math.Sin(phase * (n + 1));
            }

            if (preset.Click > 0)
            {
                var white = random.NextDouble() * 2 - 1;
                noiseState += noiseCoeff * (white - noiseState);

                // Шум живёт 3 мс: это «палец коснулся клавиши», а не шорох.
                value += noiseState * Math.Exp(-t / 0.003) * preset.Click * 1.6;
            }

            samples[i] = value * attack * release;

            // Скольжение тона вниз: ровный синус воспринимается как писк,
            // а съезжающий вниз — как мягкое нажатие.
            var freq = preset.EndHz + (preset.StartHz - preset.EndHz) * Math.Exp(-t / preset.GlideTau);
            phase = (phase + 2 * Math.PI * freq / SampleRate) % (2 * Math.PI);
        }

        // Нормировка по RMS, а не по пику: «тик» и «колокольчик» при равном пике
        // звучат по-разному громко. Пик при этом не пускаем к перегрузу.
        var max = 0.0;
        var sumSquares = 0.0;
        for (var i = 0; i < sampleCount; i++)
        {
            var abs = Math.Abs(samples[i]);
            if (abs > max) max = abs;
            sumSquares += samples[i] * samples[i];
        }

        var rms = Math.Sqrt(sumSquares / sampleCount);
        var gain = rms > 1e-9 ? preset.Level / rms : 1.0;
        if (max > 0 && max * gain > 0.75) gain = 0.75 / max;

        var pcm = new byte[sampleCount * 2];
        for (var i = 0; i < sampleCount; i++)
        {
            var value = Math.Clamp(samples[i] * gain, -1.0, 1.0);
            var quantized = (short)Math.Round(value * short.MaxValue);
            pcm[i * 2] = (byte)(quantized & 0xFF);
            pcm[i * 2 + 1] = (byte)((quantized >> 8) & 0xFF);
        }

        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            var dataSize = pcm.Length;

            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + dataSize);
            w.Write(Encoding.ASCII.GetBytes("WAVE"));

            w.Write(Encoding.ASCII.GetBytes("fmt "));
            w.Write(16);                 // размер fmt-чанка
            w.Write((short)1);           // PCM
            w.Write((short)1);           // mono
            w.Write(SampleRate);
            w.Write(SampleRate * 2);     // байт в секунду
            w.Write((short)2);           // block align
            w.Write((short)16);          // бит на сэмпл

            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(dataSize);
            w.Write(pcm);
        }

        return ms.ToArray();
    }
}
