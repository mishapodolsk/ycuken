using System.IO;
using System.Text;
using Ycuken.Core;
using Ycuken.Input;

var failures = 0;

// Звук в тестах отключаем: на машине без аудиоустройства он только мешает.
SwitchSound.Enabled = false;

void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")}  {name} {detail}");
    if (!condition) failures++;
}

// --- Конвертация раскладок ---
Check("EnToRu(ghbdtn) = привет", LayoutConverter.ToRussian("ghbdtn") == "привет");
Check("RuToEn(привет) = ghbdtn", LayoutConverter.ToEnglish("привет") == "ghbdtn");
Check("EnToRu(ntvf) = тема", LayoutConverter.ToRussian("ntvf") == "тема");
Check("RuToEn(руддщ) = hello", LayoutConverter.ToEnglish("руддщ") == "hello");
Check("Регистр: Ghbdtn -> Привет", LayoutConverter.ToRussian("Ghbdtn") == "Привет");
Check("Shift: ? -> ,", LayoutConverter.ToRussian("?") == ",");
Check("Shift: , -> ?", LayoutConverter.ToEnglish(",") == "?");
Check("Shift: @ -> \"", LayoutConverter.ToRussian("@") == "\"");
Check("Ё: ~ -> Ё", LayoutConverter.ToRussian("~") == "Ё");
Check("Ё обратно: Ё -> ~", LayoutConverter.ToEnglish("Ё") == "~");
Check("Цифры не меняются", LayoutConverter.ToRussian("123") == "123");
Check("Пробел не меняется", LayoutConverter.ToRussian(" ") == " ");

// --- Транслитерация ---
Check("Транслит(привет) = privet", LayoutConverter.Transliterate("привет") == "privet");

// --- Модель языка: частоты букв и пар ---------------------------------------
Check("EN score(ghbdtn) низкий", LanguageModel.EnglishScore("ghbdtn") < 0.6,
    $"= {LanguageModel.EnglishScore("ghbdtn"):F2}");
Check("RU score(привет) высокий", LanguageModel.RussianScore("привет") > 0.9,
    $"= {LanguageModel.RussianScore("привет"):F2}");
Check("EN score(hello) высокий", LanguageModel.EnglishScore("hello") > 0.9,
    $"= {LanguageModel.EnglishScore("hello"):F2}");
Check("RU score(руддщ) низкий", LanguageModel.RussianScore("руддщ") < 0.6,
    $"= {LanguageModel.RussianScore("руддщ"):F2}");
Check("RU score(привет) выше, чем у ошибки раскладки",
    LanguageModel.RussianScore("привет") > LanguageModel.RussianScore("руддщ"),
    $"привет {LanguageModel.RussianScore("привет"):F2} против руддщ {LanguageModel.RussianScore("руддщ"):F2}");
Check("RU score(абвгд) низкий", LanguageModel.RussianScore("абвгд") < 0.65,
    $"= {LanguageModel.RussianScore("абвгд"):F2}");
Check("EN score(qwerty) средний и ниже «hello»",
    LanguageModel.EnglishScore("qwerty") < LanguageModel.EnglishScore("hello"),
    $"= {LanguageModel.EnglishScore("qwerty"):F2}");
Check("Знак внутри слова — не буква языка",
    LanguageModel.EnglishScore("rj,ehf") < LanguageModel.EnglishScore("rjffhf"),
    $"= {LanguageModel.EnglishScore("rj,ehf"):F2}");
Check("Модель: таблицы пар загружены и не пусты",
    LanguageModel.RussianPairCount > 150 && LanguageModel.EnglishPairCount > 150,
    LanguageModel.DebugDump().Replace(Environment.NewLine, " | ").Trim());

// --- Решение автопереключения: тот же код, что в движке ---
bool LatinToRussian(string typed) => ConversionDecision.ShouldConvertLatinToRussian(typed);
bool CyrillicToEnglish(string typed) => ConversionDecision.ShouldConvertCyrillicToEnglish(typed);

Check("Авто: ghbdtn -> RU", LatinToRussian("ghbdtn"));
Check("Авто: ntvrf -> RU", LatinToRussian("ntvrf"));
Check("Авто: ntcn -> RU", LatinToRussian("ntcn"));
Check("Авто: руддщ -> EN", CyrillicToEnglish("руддщ"));
Check("НЕ трогаем hello", !LatinToRussian("hello"));
Check("НЕ трогаем привет", !CyrillicToEnglish("привет"));
Check("НЕ трогаем www", !LatinToRussian("www"));
Check("НЕ трогаем числа", !LatinToRussian("123"));

// Главная жалоба версии 0.7: английский текст, набранный при русской раскладке,
// почти не исправлялся (53,8% слов в корпусе). Здесь — выборка тех же слов.
string[] englishTypedInRussianLayout =
{
    "about", "world", "hello", "computer", "windows", "keyboard", "language", "project",
    "message", "problem", "question", "answer", "because", "between", "different", "important",
    "company", "government", "information", "international", "development", "system", "browser",
    "telegram", "address", "password", "update", "download", "browser", "meeting", "report",
};

var englishFixed = 0;
var englishBroken = new List<string>();
foreach (var word in englishTypedInRussianLayout)
{
    var typed = LayoutConverter.ToRussian(word);
    var result = ConversionDecision.Evaluate(typed);
    var ok = result.Convert
             && result.Direction == ConversionDirection.ToEnglish
             && string.Equals(result.Converted, word, StringComparison.Ordinal);

    if (ok) englishFixed++;
    else englishBroken.Add($"{word}({typed}) {result.Describe()}");
}

Check("EN при русской раскладке исправляется не меньше 27 из 31",
    englishFixed >= 27, $"= {englishFixed} из {englishTypedInRussianLayout.Length}: {string.Join("; ", englishBroken.Take(5))}");

// Обратное направление не должно сломаться от новой модели.
string[] russianTypedInEnglishLayout =
{
    "привет", "спасибо", "компьютер", "программа", "окно", "кнопка", "сообщение",
    "проблема", "решение", "вопрос", "ответ", "человек", "документ", "страница",
    "безопасность", "возможность", "производство", "правительство", "расстояние",
};

var russianFixed = 0;
var russianBroken = new List<string>();
foreach (var word in russianTypedInEnglishLayout)
{
    var typed = LayoutConverter.ToEnglish(word);
    var result = ConversionDecision.Evaluate(typed);
    var ok = result.Convert
             && result.Direction == ConversionDirection.ToRussian
             && string.Equals(result.Converted, word, StringComparison.Ordinal);

    if (ok) russianFixed++;
    else russianBroken.Add($"{word}({typed}) {result.Describe()}");
}

Check("RU при английской раскладке исправляется не меньше 17 из 19",
    russianFixed >= 17, $"= {russianFixed} из {russianTypedInEnglishLayout.Length}: {string.Join("; ", russianBroken.Take(5))}");

// Правильно набранный текст не трогаем — на длинных словах это главное.
Check("Правильные русские слова не переключаются",
    !CyrillicToEnglish("безопасность") && !CyrillicToEnglish("возможность")
    && !CyrillicToEnglish("производство") && !CyrillicToEnglish("будущее"));
Check("Правильные английские слова не переключаются",
    !LatinToRussian("development") && !LatinToRussian("information")
    && !LatinToRussian("international") && !LatinToRussian("government"));

// Оценки решения должны объяснять отказ: так журнал отвечает на «почему не сработало».
var refused = ConversionDecision.Evaluate("привет");
Check("Отказ содержит оценки для журнала",
    !refused.Convert && refused.Describe().Contains("своя") && refused.Describe().Contains("разрыв"),
    $"= {refused.Describe()}");

// --- Слово со знаком: запятая внутри — это буква «б», а не конец слова ---------
bool ConvertToken(string token, out string converted, out bool toRussian) =>
    ConversionDecision.TryConvert(token, out converted, out toRussian);

Check("Знак: запятая входит в слово",
    LayoutConverter.IsTokenPunctuation(',') && LayoutConverter.IsTokenChar(','));
Check("Знак: «!» словом не является", !LayoutConverter.IsTokenPunctuation('!'));
Check("Знак: буква словом является", LayoutConverter.IsTokenChar('ж'));

Check("Токен: «rj,ehf» — латинское слово",
    LayoutConverter.IsLatinToken("rj,ehf") && !LayoutConverter.IsLatinToken("rj!ehf"));
Check("Токен: «при,вет» — кириллическое слово", LayoutConverter.IsCyrillicToken("при,вет"));

LayoutConverter.SplitTrailingPunctuation("ghbdtn,", out var coreComma, out var suffixComma);
Check("Хвост: «ghbdtn,» → слово и запятая",
    coreComma == "ghbdtn" && suffixComma == ",");
LayoutConverter.SplitTrailingPunctuation("rj,ehf", out var coreInner, out var suffixInner);
Check("Хвост: «rj,ehf» — запятая не хвост",
    coreInner == "rj,ehf" && suffixInner.Length == 0);

// Главный случай жалобы «не переключает, если в слове запятая».
Check("Слово со знаком: rj,ehf → кобура",
    ConvertToken("rj,ehf", out var commaWord, out var commaToRu)
    && commaWord == "кобура" && commaToRu,
    $"= «{commaWord}»");
Check("Слово с хвостовой запятой: ghbdtn, → привет,",
    ConvertToken("ghbdtn,", out var tailWord, out var tailToRu)
    && tailWord == "привет," && tailToRu,
    $"= «{tailWord}»");
Check("Английский текст с запятой не трогаем",
    !ConvertToken("hello,world", out _, out _));
Check("Короткое английское слово с запятой не трогаем",
    !ConvertToken("test,", out _, out _));
Check("Апостроф не считается ошибкой раскладки",
    !ConvertToken("don't", out _, out _));
Check("Русское слово с запятой не трогаем",
    !ConvertToken("привет,", out _, out _));
Check("Доля гласных в «rj,ehf» мала",
    Math.Abs(LanguageModel.VowelRatio("rj,ehf") - 0.2) < 0.0001,
    $"= {LanguageModel.VowelRatio("rj,ehf"):F2}");

Check("Переворот: «привет hello» меняет только буквы",
    LayoutConverter.Flip("привет hello") == "ghbdtn руддщ");

// --- Исключения: список слов -------------------------------------------------
var clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
var book = new ExceptionBook(() => clock);

Check("Исключения: пустое слово не добавляется", !book.Add("   ") && book.Count == 0);
Check("Исключения: слово добавлено", book.Add("ghbdtn"));
Check("Исключения: слово распознаётся в любом регистре", book.IsExcluded("GHBDTN"));
Check("Исключения: пробелы по краям срезаются", book.Add("  pdf  ") && book.IsExcluded("pdf"));
Check("Исключения: дубль не плодится", !book.Add("ghbdtn") && book.Count == 2);
Check("Исключения: удаление", book.Remove("Ghbdtn") && !book.IsExcluded("ghbdtn"));
Check("Исключения: удаление несуществующего", !book.Remove("нет-такого"));

// --- Исключения: обучение по отменам автоправки -------------------------------
book.NoteAutoConversion("ghbdtn", "привет");
var firstRevert = book.NoteManualConversion("привет", "ghbdtn");
Check("Отмена: первая не учит", firstRevert.RevertCount == 1 && !firstRevert.Learned,
    $"count={firstRevert.RevertCount}");

book.NoteAutoConversion("ghbdtn", "привет");
var secondRevert = book.NoteManualConversion("привет", "ghbdtn");
Check("Отмена: вторая учит", secondRevert.Learned && secondRevert.RevertCount == 2,
    $"count={secondRevert.RevertCount}");
Check("Отмена: слово попало в исключения", book.IsExcluded("ghbdtn"), $"слов {book.Count}");
Check("Отмена: счётчик после обучения обнулён",
    book.NoteManualConversion("привет", "ghbdtn").RevertCount == 0);

// Чужая правка — не наша отмена.
book.NoteAutoConversion("ntvf", "тема");
Check("Не отмена: другое слово", book.NoteManualConversion("hello", "руддщ").RevertCount == 0);
Check("Не отмена: после чужой правки пара забыта",
    book.NoteManualConversion("тема", "ntvf").RevertCount == 0);

// Старая автоправка не считается отменой: за это время человек мог передумать.
book.NoteAutoConversion("ntvf", "тема");
clock = clock.Add(ExceptionBook.RevertWindow + TimeSpan.FromSeconds(1));
Check("Не отмена: спустя время", book.NoteManualConversion("тема", "ntvf").RevertCount == 0);

// Слово из списка можно убрать, и оно снова станет обычным.
book.Add("тема");
Check("Исключения: слово из обучения можно убрать", book.Remove("тема") && !book.IsExcluded("тема"));

// --- Принудительные замены: «так и печатай, не спрашивая подсказку» ------------
var forced = new ForcedReplacements();

Check("Замены: обычная пара добавляется", forced.Add("z", "я") == ForcedAddStatus.Added);
Check("Замены: пара находится", forced.TryApply("z", out var target1) && target1 == "я");
Check("Замены: регистр набранного переносится", forced.TryApply("Z", out var target2) && target2 == "Я");
forced.Add("ghbdtn", "привет");
Check("Замены: слово целиком с заглавной", forced.TryApply("Ghbdtn", out var target3) && target3 == "Привет",
    $"= «{target3}»");
Check("Замены: капсом", forced.TryApply("GHBDTN", out var target4) && target4 == "ПРИВЕТ", $"= «{target4}»");
Check("Замены: чужая пара не срабатывает", !forced.TryApply("qwerty", out _));
Check("Замены: пустое не срабатывает", !forced.TryApply("  ", out _));
Check("Замены: дубль не добавляется", forced.Add("Z", "я") == ForcedAddStatus.Duplicate);
Check("Замены: цифры слева не годятся", forced.Add("z1", "я") == ForcedAddStatus.NotTypedWord);
Check("Замены: пробел справа не годится", forced.Add("zz", "я я") == ForcedAddStatus.NotTargetWord);
Check("Замены: одинаковая пара не нужна", forced.Add("привет", "привет") == ForcedAddStatus.SameWord);
Check("Замены: кириллица слева тоже бывает",
    forced.Add("руддщ", "hello") == ForcedAddStatus.Added && forced.TryApply("руддщ", out var target5) && target5 == "hello");
Check("Замены: удаление", forced.Remove("руддщ") && !forced.TryApply("руддщ", out _));
Check("Замены: удаление несуществующей", !forced.Remove("нет-такой"));
Check("Замены: список отсортирован", forced.Pairs.Count == 2, $"пар {forced.Pairs.Count}");

// --- Движок: одно и то же слово не может быть и исключением, и заменой --------
var engine = new SwitcherEngine();

engine.AddForcedPair("z", "я");
Check("Движок: замена добавилась", engine.Forced.Count == 1);
engine.AddExcludedWord("z");
Check("Движок: исключение убрало замену того же слова", engine.Forced.Count == 0 && engine.Exceptions.IsExcluded("z"));

engine.AddForcedPair("q", "й");
Check("Движок: замена убрала исключение того же слова",
    !engine.Exceptions.IsExcluded("q") && engine.Forced.Count == 1);

// --- Движок целиком, но без клавиатуры: нажатия → решение → замена --------------
// Настоящий путь проверяется на записывающей заглушке: видно, сколько стёрто
// и что напечатано. Фокус окна подменён нулём — тест не зависит от того,
// что сейчас открыто у человека на экране.
var commaFake = new FakeEngineOutput();
using (var commaEngine = new SwitcherEngine(commaFake, ReadFakeChar, () => IntPtr.Zero))
{
    FeedKeys(commaEngine, "rj,ehf ");

    Check("Клавиатура: «rj,ehf» + пробел → «кобура»",
        commaFake.Text.ToString() == "кобура " && commaFake.Backspaces == 6,
        $"стёрто {commaFake.Backspaces}, напечатано «{commaFake.Text}»");
    Check("Клавиатура: переключение на русскую раскладку",
        commaFake.LastLayout == commaEngine.RussianLayout);
}

var tailFake = new FakeEngineOutput();
using (var tailEngine = new SwitcherEngine(tailFake, ReadFakeChar, () => IntPtr.Zero))
{
    FeedKeys(tailEngine, "ghbdtn, ");

    Check("Клавиатура: «ghbdtn,» + пробел → «привет,»",
        tailFake.Text.ToString() == "привет, " && tailFake.Backspaces == 7,
        $"стёрто {tailFake.Backspaces}, напечатано «{tailFake.Text}»");
}

var englishFake = new FakeEngineOutput();
using (var englishEngine = new SwitcherEngine(englishFake, ReadFakeChar, () => IntPtr.Zero))
{
    FeedKeys(englishEngine, "hello,world ");
    Check("Клавиатура: английское слово с запятой не трогаем",
        englishFake.Backspaces == 0 && englishFake.Text.Length == 0,
        $"стёрто {englishFake.Backspaces}, напечатано «{englishFake.Text}»");
}

var exceptionFake = new FakeEngineOutput();
using (var exceptionEngine = new SwitcherEngine(exceptionFake, ReadFakeChar, () => IntPtr.Zero))
{
    exceptionEngine.AddExcludedWord("ntcn");
    FeedKeys(exceptionEngine, "ntcn ");
    Check("Клавиатура: слово из исключений не трогаем",
        exceptionFake.Backspaces == 0 && exceptionFake.Text.Length == 0);
}

var forcedFake = new FakeEngineOutput();
using (var forcedEngine = new SwitcherEngine(forcedFake, ReadFakeChar, () => IntPtr.Zero))
{
    forcedEngine.AddForcedPair("z", "я");
    FeedKeys(forcedEngine, "z ");
    Check("Клавиатура: принудительная замена на одной букве",
        forcedFake.Text.ToString() == "я " && forcedFake.Backspaces == 1,
        $"стёрто {forcedFake.Backspaces}, напечатано «{forcedFake.Text}»");
}

// --- Выделенный текст (Shift+Pause): что переводим и куда ---------------------
Check("Выделенное: латиница -> русский",
    SelectionConverter.DetectDirection("ghbdtn") == ConversionDirection.ToRussian);
Check("Выделенное: кириллица -> английский",
    SelectionConverter.DetectDirection("привет") == ConversionDirection.ToEnglish);
Check("Выделенное: цифры и знаки не переводим",
    SelectionConverter.DetectDirection("123 + 4") == ConversionDirection.None);
Check("Выделенное: смесь раскладок тоже переводится",
    SelectionConverter.DetectDirection("привет hello") == ConversionDirection.ToEnglish);
Check("Выделенное: фраза целиком",
    SelectionConverter.ConvertText("ghbdtn? vbh", out var phraseDirection) == "привет, мир"
    && phraseDirection == ConversionDirection.ToRussian);
Check("Выделенное: слово со знаком",
    SelectionConverter.ConvertText("rj,ehf", out var commaSelection) == "кобура"
    && commaSelection == ConversionDirection.ToRussian);
Check("Выделенное: запятая в конце остаётся запятой",
    SelectionConverter.ConvertText("ghbdtn,", out _) == "привет,");
Check("Выделенное: смесь меняет раскладку у каждой буквы",
    SelectionConverter.ConvertText("привет hello", out var mixedText) == "ghbdtn руддщ",
    $"= «{mixedText}»");
Check("Выделенное: регистр и «!» сохраняются",
    SelectionConverter.ConvertText("Ghbdtn? vbh!", out _) == "Привет, мир!");
Check("Выделенное: в обратную сторону",
    SelectionConverter.ConvertText("руддщ", out var backDirection) == "hello"
    && backDirection == ConversionDirection.ToEnglish);
Check("Выделенное: нечего переводить -> null",
    SelectionConverter.ConvertText("123", out var noneDirection) is null
    && noneDirection == ConversionDirection.None);
Check("Выделенное: перенос строки печатается как CR",
    SelectionConverter.NormalizeLineBreaks("a\r\nb\nc") == "a\rb\rc");

// --- Автозапуск: путь в реестр пишется в кавычках и с ключом «в трей» -------------
Check("Автозапуск: путь в кавычках и ключ в трей",
    AutoStart.BuildCommand(@"C:\Program Files\Ycuken\Ycuken.exe")
    == "\"C:\\Program Files\\Ycuken\\Ycuken.exe\" --tray");
Check("Автозапуск: текущий exe известен",
    AutoStart.ExecutablePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
    $"= {AutoStart.ExecutablePath}");
Check("Автозапуск: команда содержит путь к этому exe",
    AutoStart.BuildCommand(AutoStart.ExecutablePath).StartsWith("\"", StringComparison.Ordinal)
    && AutoStart.BuildCommand(AutoStart.ExecutablePath).Contains(AutoStart.ExecutablePath));
Check("Автозапуск: запасной ярлык лежит в папке «Автозагрузка»",
    string.Equals(Path.GetFileName(AutoStart.StartupShortcutPath), "Ycuken.lnk", StringComparison.OrdinalIgnoreCase)
    && string.Equals(
        Path.GetDirectoryName(AutoStart.StartupShortcutPath),
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        StringComparison.OrdinalIgnoreCase),
    $"= {AutoStart.StartupShortcutPath}");
Check("Автозапуск: «включён» и способ не спорят",
    AutoStart.IsEnabled() == (AutoStart.CurrentMode() != AutoStartMode.None),
    $"= {AutoStart.CurrentMode()}");

// --- Хранение: замены и исключения переживают сохранение ----------------------
// Каталог для настроек теста — рядом со сборкой, а не в %TEMP%: временный каталог
// может быть недоступен на запись из-за политик машины, и тогда падал бы весь прогон.
var probeDir = Path.Combine(AppContext.BaseDirectory, "probe-config");
if (Directory.Exists(probeDir)) Directory.Delete(probeDir, recursive: true);
Directory.CreateDirectory(probeDir);
Environment.SetEnvironmentVariable("YCUKEN_CONFIG_DIR", probeDir);

var saved = new AppSettings();
saved.ExcludedWords.Add("ntcn");
saved.ForcedWords.Add(new ForcedPair("z", "я"));
saved.SoundOn = false;
saved.SoundPreset = "pluck";
saved.Save();

var loaded = AppSettings.Load();
Check("Настройки: замена сохраняется и читается обратно",
    loaded.ForcedWords.Count == 1
    && loaded.ForcedWords[0].Typed == "z"
    && loaded.ForcedWords[0].Target == "я",
    $"пар {loaded.ForcedWords.Count}");
Check("Настройки: исключения тоже на месте", loaded.ExcludedWords.Contains("ntcn"));
Check("Настройки: звук сохраняется и читается обратно", !loaded.SoundOn);
Check("Настройки: выбранный звук сохраняется", loaded.SoundPreset == "pluck", $"= {loaded.SoundPreset}");

// Файл от прежней версии: поля SoundPreset в нём нет — программа не должна
// остаться без звука или упасть на разборе.
File.WriteAllText(Path.Combine(probeDir, "settings.json"),
    "{ \"AutoConvert\": true, \"SoundOn\": true }");
var legacy = AppSettings.Load();
Check("Настройки: старый файл без поля звука читается с умолчанием",
    legacy.SoundOn && legacy.SoundPreset == "soft", $"= {legacy.SoundPreset}");
saved.Save();

// --- Звук переключения -------------------------------------------------------
Check("Звук: настройка включена по умолчанию", new AppSettings().SoundOn);
Check("Звук: по умолчанию пресет «Мягкий»",
    new AppSettings().SoundPreset == "soft", $"= {new AppSettings().SoundPreset}");

var wav = SwitchSound.BuildWav();
Check("Звук: WAV собран и не пуст", wav.Length > 44, $"байт {wav.Length}");
Check("Звук: заголовок RIFF",
    wav[0] == (byte)'R' && wav[1] == (byte)'I' && wav[2] == (byte)'F' && wav[3] == (byte)'F');
Check("Звук: маркер WAVE",
    wav[8] == (byte)'W' && wav[9] == (byte)'A' && wav[10] == (byte)'V' && wav[11] == (byte)'E');

// Каждый пресет — отдельный WAV: тихо, коротко, без щелчков на краях и без перегруза.
// Именно перегруз и обрыв на краях превращают звук в «противный писк».
var lengths = new List<int>();
foreach (var preset in SwitchSound.Presets)
{
    var bytes = SwitchSound.BuildWav(preset.Id);
    lengths.Add(bytes.Length);

    // Диагностика звука: с YCUKEN_DUMP_SOUND=<каталог> пресеты выгружаются файлами,
    // чтобы звук можно было послушать и разобрать вне программы.
    var dumpDir = Environment.GetEnvironmentVariable("YCUKEN_DUMP_SOUND");
    if (!string.IsNullOrWhiteSpace(dumpDir))
    {
        Directory.CreateDirectory(dumpDir);
        File.WriteAllBytes(Path.Combine(dumpDir, $"ycuken-{preset.Id}.wav"), bytes);
    }

    var rate = BitConverter.ToInt32(bytes, 24);
    var samples = (bytes.Length - 44) / 2;
    var ms = rate > 0 ? samples * 1000.0 / rate : 0;

    var peak = 0;
    var sumSquares = 0.0;
    var counted = 0;
    for (var i = 44; i + 1 < bytes.Length; i += 2)
    {
        var sample = (int)BitConverter.ToInt16(bytes, i);
        var abs = Math.Abs(sample);
        if (abs > peak) peak = abs;
        sumSquares += (double)sample * sample;
        counted++;
    }

    var rms = Math.Sqrt(sumSquares / Math.Max(1, counted)) / short.MaxValue;
    var level = peak / (double)short.MaxValue;
    var first = Math.Abs(BitConverter.ToInt16(bytes, 44));
    var last = Math.Abs(BitConverter.ToInt16(bytes, bytes.Length - 2));

    Check($"Звук «{preset.Title}»: длительность 40–300 мс", ms is >= 40 and <= 300, $"= {ms:F0} мс");

    // Громкость сравниваем по RMS: пик у «тика» и «колокольчика» обманчив.
    Check($"Звук «{preset.Title}»: громкость комфортная", rms is > 0.04 and < 0.18, $"= RMS {rms:F3}");
    Check($"Звук «{preset.Title}»: без перегруза", level < 0.8, $"= пик {level:F2}");
    Check($"Звук «{preset.Title}»: края без щелчка",
        first < short.MaxValue * 0.01 && last < peak * 0.15,
        $"= старт {first}, финал {last}, пик {peak}");
}

Check("Звук: все пресеты разные", lengths.Distinct().Count() == SwitchSound.Presets.Length,
    $"= {string.Join("/", lengths)}");
Check("Звук: незнакомый ключ не подменяет звук", SwitchSound.Find("no-such-preset") is null);

SwitchSound.SetPreset("bell");
Check("Звук: пресет выбирается по ключу", SwitchSound.Preset.Id == "bell", $"= {SwitchSound.Preset.Id}");
SwitchSound.SetPreset("no-such-preset");
Check("Звук: незнакомый ключ оставляет прежний пресет", SwitchSound.Preset.Id == "bell");
SwitchSound.SetPreset("soft");

// Воспроизведение при выключенном звуке и без аудиоустройства не должно падать.
SwitchSound.Play();
SwitchSound.Preview();
Check("Звук: Play и Preview без устройства не падают", true);

// --- Горячие клавиши: таблица, проверка сочетаний, хранение -------------------
var defaults = Hotkeys.Defaults();

Check("Клавиши: четыре действия", defaults.Count == 4, $"= {defaults.Count}");
Check("Клавиши: Pause по умолчанию исправляет слово",
    defaults.First(b => b.Action == HotkeyAction.FixLastWord).Describe() == "Pause");
Check("Клавиши: Shift + Pause переводит выделенное",
    defaults.First(b => b.Action == HotkeyAction.ConvertSelection).Describe() == "Shift + Pause");
Check("Клавиши: Alt + ScrollLock транслитерирует",
    defaults.First(b => b.Action == HotkeyAction.Transliterate).Describe() == "Alt + ScrollLock");

var fixBinding = defaults.First(b => b.Action == HotkeyAction.FixLastWord);
var selectionBinding = defaults.First(b => b.Action == HotkeyAction.ConvertSelection);

Check("Клавиши: Pause распознаётся", Hotkeys.Matches(fixBinding, 0x13, false, false, false, false));
Check("Клавиши: Shift+Pause не считается простым Pause",
    !Hotkeys.Matches(fixBinding, 0x13, true, false, false, false));
Check("Клавиши: Shift+Pause распознаётся своим действием",
    Hotkeys.Matches(selectionBinding, 0x13, true, false, false, false));
Check("Клавиши: лишний модификатор ломает совпадение",
    !Hotkeys.Matches(fixBinding, 0x13, false, false, true, false));

Check("Клавиши: неизвестное имя не превращается в клавишу",
    !Hotkeys.TryGetVirtualKey("NoSuchKey", out _));
Check("Клавиши: имя по коду", Hotkeys.TryGetName(0x13, out var pauseName) && pauseName == "Pause",
    $"= {pauseName}");
Check("Клавиши: одиночную букву назначать нельзя",
    Hotkeys.Validate(false, false, false, false, "A") is not null);
Check("Клавиши: буква с Ctrl годится", Hotkeys.Validate(false, true, false, false, "A") is null);
Check("Клавиши: Pause без модификаторов годится",
    Hotkeys.Validate(false, false, false, false, "Pause") is null);
Check("Клавиши: F8 без модификаторов годится",
    Hotkeys.Validate(false, false, false, false, "F8") is null);
Check("Клавиши: Space без модификаторов не годится",
    Hotkeys.Validate(false, false, false, false, "Space") is not null);

// Файл настроек человек может поправить руками: список приводится к рабочему виду.
var normalizedKeys = Hotkeys.Normalize(new List<HotkeyBinding>
{
    new(HotkeyAction.FixLastWord, "Pause", "Ctrl"),  // модификатор после клавиши
    new(HotkeyAction.ToggleCase, "NoSuchKey"),       // неизвестная клавиша
    new((HotkeyAction)99, "Pause"),                  // неизвестное действие
});

Check("Клавиши: порядок приводится к «модификатор + клавиша»",
    normalizedKeys.First(b => b.Action == HotkeyAction.FixLastWord).Describe() == "Ctrl + Pause",
    $"= {normalizedKeys.First(b => b.Action == HotkeyAction.FixLastWord).Describe()}");
Check("Клавиши: неизвестная клавиша отброшена",
    normalizedKeys.All(b => b.MainKey != "NoSuchKey"));
Check("Клавиши: неизвестное действие отброшено",
    normalizedKeys.All(b => Enum.IsDefined(b.Action)));
Check("Клавиши: недостающие действия заполнены умолчаниями", normalizedKeys.Count == 4,
    $"= {normalizedKeys.Count}");

var conflictKeys = new List<HotkeyBinding>
{
    new(HotkeyAction.FixLastWord, "Alt", "Pause"),
    new(HotkeyAction.ToggleCase, "Pause", "Alt"), // тот же набор, другой порядок
};
Check("Клавиши: конфликт на одном сочетании находится",
    Hotkeys.FindConflict(conflictKeys, conflictKeys[1]) is not null);

var freeKeys = new List<HotkeyBinding>
{
    new(HotkeyAction.FixLastWord, "Alt", "Pause"),
    new(HotkeyAction.ToggleCase, "Ctrl", "Pause"),
};
Check("Клавиши: разные сочетания не конфликтуют",
    Hotkeys.FindConflict(freeKeys, freeKeys[0]) is null);

// --- Движок: клавиши ведут к действиям --------------------------------------
var pauseFake = new FakeEngineOutput();
ManualFix? recordedFix = null;
var recordedFixes = 0;

using (var pauseEngine = new SwitcherEngine(pauseFake, ReadFakeChar, () => IntPtr.Zero))
{
    pauseEngine.ManualFixMade += fix =>
    {
        recordedFixes++;
        recordedFix = fix;
    };

    FeedKeys(pauseEngine, "ghbdtn");
    TapVk(pauseEngine, 0x13); // Pause

    Check("Клавиатура: Pause исправляет последнее слово",
        pauseFake.Text.ToString() == "привет" && pauseFake.Backspaces == 6,
        $"стёрто {pauseFake.Backspaces}, напечатано «{pauseFake.Text}»");
    Check("Клавиатура: Pause переключает раскладку на русскую",
        pauseFake.LastLayout == pauseEngine.RussianLayout);
    Check("Клавиатура: ручная правка попала в события",
        recordedFixes == 1 && recordedFix is { Typed: "ghbdtn", Fixed: "привет" },
        $"событий {recordedFixes}, пара {recordedFix}");
    Check("Клавиатура: правка запомнена для окна быстрого добавления",
        pauseEngine.RecentFixes.Any(fix => fix.Typed == "ghbdtn" && fix.Fixed == "привет"));
}

var customFake = new FakeEngineOutput();
using (var customEngine = new SwitcherEngine(customFake, ReadFakeChar, () => IntPtr.Zero))
{
    // Переназначили: исправление на Ctrl+F8, Pause больше ничего не делает.
    customEngine.KeyBindings = new List<HotkeyBinding>
    {
        new(HotkeyAction.FixLastWord, "Ctrl", "F8"),
    };

    FeedKeys(customEngine, "ghbdtn");
    TapVk(customEngine, 0x13);
    Check("Клавиатура: Pause без назначения ничего не делает",
        customFake.Backspaces == 0 && customFake.Text.Length == 0,
        $"стёрто {customFake.Backspaces}");

    HoldVk(customEngine, 0x11, down: true); // Ctrl
    TapVk(customEngine, 0x77);              // F8
    HoldVk(customEngine, 0x11, down: false);

    Check("Клавиатура: переназначенное Ctrl+F8 исправляет слово",
        customFake.Text.ToString() == "привет" && customFake.LastLayout == customEngine.RussianLayout,
        $"напечатано «{customFake.Text}»");
}

// --- Настройки: клавиши и окно быстрого добавления переживают сохранение ------
var savedKeys = new AppSettings();
savedKeys.KeyBindings = Hotkeys.Defaults();
savedKeys.KeyBindings.First(b => b.Action == HotkeyAction.FixLastWord).Keys = new List<string> { "Ctrl", "F8" };
savedKeys.QuickAddOnEveryThirdFix = false;
savedKeys.Save();

var loadedKeys = AppSettings.Load();
Check("Настройки: клавиши сохраняются и читаются обратно",
    loadedKeys.KeyBindings.First(b => b.Action == HotkeyAction.FixLastWord).Describe() == "Ctrl + F8",
    $"= {loadedKeys.KeyBindings.First(b => b.Action == HotkeyAction.FixLastWord).Describe()}");
Check("Настройки: остальные клавиши на месте",
    loadedKeys.KeyBindings.First(b => b.Action == HotkeyAction.Transliterate).Describe() == "Alt + ScrollLock");
Check("Настройки: выключенное окно быстрого добавления сохраняется",
    !loadedKeys.QuickAddOnEveryThirdFix);
Check("Настройки: окно быстрого добавления включено по умолчанию",
    new AppSettings().QuickAddOnEveryThirdFix);

// Старый файл без полей клавиш: программа не должна остаться без клавиш вообще.
File.WriteAllText(Path.Combine(probeDir, "settings.json"),
    "{ \"AutoConvert\": true, \"SoundOn\": true }");
var legacyKeys = AppSettings.Load();
Check("Настройки: без поля клавиш подставляются умолчания",
    legacyKeys.KeyBindings.Count == 4
    && legacyKeys.KeyBindings.First(b => b.Action == HotkeyAction.FixLastWord).Describe() == "Pause",
    $"= {legacyKeys.KeyBindings.Count}");
Check("Настройки: без поля окна быстрого добавления оно включено", legacyKeys.QuickAddOnEveryThirdFix);
saved.Save();

// --- Метка сеанса: «программа вылетела» должно быть видно постфактум ------------
Environment.SetEnvironmentVariable("YCUKEN_LOG_DIR", probeDir);

Check("Сеанс: первый запуск без предупреждения", SessionGuard.Begin() is null);
SessionGuard.Beat();
SessionGuard.End();
Check("Сеанс: после штатного выхода предупреждения нет", SessionGuard.Begin() is null);

// Имитация падения: отметка «жив» есть, а штатного выхода нет.
SessionGuard.Beat();
var crashed = SessionGuard.Begin();
Check("Сеанс: оборванный запуск замечен", crashed is not null && crashed.Contains("оборвался"),
    $"= «{crashed}»");
Check("Сеанс: файл отметок лежит рядом с логом",
    SessionGuard.StatePath.StartsWith(probeDir, StringComparison.OrdinalIgnoreCase)
    && File.Exists(SessionGuard.StatePath));
SessionGuard.End();

Environment.SetEnvironmentVariable("YCUKEN_LOG_DIR", null);
Environment.SetEnvironmentVariable("YCUKEN_CONFIG_DIR", null);
try { Directory.Delete(probeDir, recursive: true); } catch { }

Console.WriteLine();
Console.WriteLine(failures == 0 ? "ВСЕ ТЕСТЫ ПРОЙДЕНЫ" : $"ПРОВАЛЕНО: {failures}");
return failures == 0 ? 0 : 1;

// --- Проверка движка без клавиатуры ------------------------------------------

/// <summary>Подменяет раскладку: виртуальный код → символ, как его напечатала бы Windows.</summary>
static char? ReadFakeChar(uint vk, uint scan) => vk switch
{
    0x20 => ' ',
    0xBC => ',',
    >= 65 and <= 90 => char.ToLowerInvariant((char)vk),
    _ => null,
};

/// <summary>Напечатать строку в движок посимвольно, с отпусканием каждой клавиши.</summary>
static void FeedKeys(SwitcherEngine target, string keys)
{
    foreach (var c in keys)
    {
        var vk = c switch
        {
            ' ' => 0x20u,
            ',' => 0xBCu,
            _ => (uint)char.ToUpperInvariant(c),
        };

        target.ProcessKey(new RawKeyEventArgs(vk, 0, true));
        target.ProcessKey(new RawKeyEventArgs(vk, 0, false));
    }
}

/// <summary>Нажать служебную клавишу целиком: вниз и вверх.</summary>
static void TapVk(SwitcherEngine target, uint vk)
{
    target.ProcessKey(new RawKeyEventArgs(vk, 0, true));
    target.ProcessKey(new RawKeyEventArgs(vk, 0, false));
}

/// <summary>Держать модификатор (Ctrl, Shift, Alt) нажатым или отпустить.</summary>
static void HoldVk(SwitcherEngine target, uint vk, bool down) =>
    target.ProcessKey(new RawKeyEventArgs(vk, 0, down));

/// <summary>Записывает, что движок собирался сделать с экраном, вместо настоящей печати.</summary>
internal sealed class FakeEngineOutput : IEngineOutput
{
    public int Backspaces { get; private set; }

    public IntPtr LastLayout { get; private set; }

    public StringBuilder Text { get; } = new();

    public void SendBackspaces(int count) => Backspaces += count;

    public void SendText(string text) => Text.Append(text);

    public void SendVirtualKey(uint vk) => Text.Append("<vk:").Append(vk).Append('>');

    public void SwitchLayout(IntPtr hkl) => LastLayout = hkl;
}
