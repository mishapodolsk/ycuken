# Диагностика «программа Йцукен здесь не запускается».
#
# Положите этот файл рядом с Ycuken.exe на проблемном компьютере и запустите:
#   ПКМ по Diag.ps1 → «Выполнить с помощью PowerShell»
# или в консоли:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\Diag.ps1
#
# Скрипт ничего не устанавливает и не меняет настройки. Он собирает сведения,
# пытается запустить программу и пишет отчёт рядом с собой (Ycuken-diag-*.txt).
# Администратор не нужен; часть проверок без него просто пропускается.

param(
    [string]$Exe = "",
    [switch]$NoLaunch,
    [int]$WaitSeconds = 25
)

$ErrorActionPreference = "SilentlyContinue"
$ProgressPreference = "SilentlyContinue"

$script:Report = New-Object System.Collections.Generic.List[string]
$script:Verdicts = New-Object System.Collections.Generic.List[string]

function Write-Line([string]$Text = "") {
    $script:Report.Add($Text)
    Write-Host $Text
}

function Write-Head([string]$Title) {
    Write-Line ""
    Write-Line ("=== " + $Title + " ===")
}

function Write-Verdict([string]$Text) {
    $script:Verdicts.Add($Text)
}

function Is-Elevated {
    try {
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        $principal = New-Object Security.Principal.WindowsPrincipal($identity)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    }
    catch { return $false }
}

function Try-Get([scriptblock]$Block, [string]$Fallback = "не удалось получить") {
    try {
        $value = & $Block
        if ($null -eq $value -or ($value -is [string] -and $value.Trim().Length -eq 0)) { return $Fallback }
        return $value
    }
    catch {
        return $Fallback
    }
}

Write-Line "Диагностика Йцукен"
Write-Line ("Время:     " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss"))
Write-Line ("Компьютер: " + $env:COMPUTERNAME + "   пользователь: " + $env:USERNAME)

# ---------------------------------------------------------------- Windows ---
Write-Head "Windows"

$os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction SilentlyContinue
$osCaption = if ($os) { $os.Caption } else { [System.Environment]::OSVersion.VersionString }
$osVersion = if ($os) { $os.Version } else { [System.Environment]::OSVersion.Version.ToString() }
$osBuild = 0
if ($osVersion -match '^(\d+)\.(\d+)\.(\d+)') { $osBuild = [int]$matches[3] }
$is64 = [Environment]::Is64BitOperatingSystem

Write-Line ("Система:   " + $osCaption)
Write-Line ("Версия:    " + $osVersion + "   сборка " + $osBuild)
Write-Line ("Разрядность: " + $(if ($is64) { "64-битная" } else { "32-битная" }))
Write-Line ("Права администратора: " + $(if (Is-Elevated) { "да" } else { "нет (это нормально)" }))

# Windows Server Core — установка без графической оболочки: WPF-окно там показать
# некуда, и программа не «сломалась», а просто не может работать в принципе.
$installType = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion" -Name InstallationType -ErrorAction SilentlyContinue).InstallationType
if ([string]::IsNullOrWhiteSpace($installType) -or $installType -eq "Client") {
    $installTypeText = "рабочая станция (Windows 10/11)"
}
else {
    $installTypeText = $installType
}
Write-Line ("Тип установки: " + $installTypeText)

# На сервере «с интерфейсом» есть компонент графической оболочки; без него Explorer
# не запускается и окно программы показать некуда.
if (Get-Command Get-WindowsFeature -ErrorAction SilentlyContinue) {
    $guiShell = Get-WindowsFeature -Name "Server-Gui-Shell" -ErrorAction SilentlyContinue
    if ($guiShell) {
        Write-Line ("Компонент «Оболочка сервера» (Server-Gui-Shell): " + $guiShell.InstallState)
        if ($guiShell.InstallState -ne "Installed") {
            Write-Verdict "На сервере не установлена графическая оболочка (Server-Gui-Shell). Это установка Server Core: программа с окном и иконкой в трее здесь работать не может. Нужен сервер с «Desktop Experience»."
        }
    }
}

$explorerProcess = Get-Process -Name explorer -ErrorAction SilentlyContinue
Write-Line ("Оболочка (explorer.exe): " + $(if ($explorerProcess) { "работает" } else { "не работает" }))
Write-Line ("Сеанс:     " + (Get-Process -Id $PID -ErrorAction SilentlyContinue).SessionId + "   (0 — служебный, без рабочего стола)")

if ($installType -match "Core") {
    Write-Verdict ("Windows Server Core: это установка без графической оболочки. Программа с окном и иконкой в трее здесь не заработает — нужен сервер с установкой «С интерфейсом рабочего стола» (Desktop Experience).")
}
elseif (-not $explorerProcess) {
    Write-Verdict "В текущем сеансе не работает explorer.exe — похоже, это служебный сеанс без рабочего стола (или Server Core). Окно программы там показать некуда: запускайте из сеанса пользователя, вошедшего на сервер."
}

# Windows Server 2022 собирается 20348: .NET 8 и WPF её поддерживают, поэтому
# «слишком старая» к серверу не относится — но падать на несуществующей сборке не должно.
if (-not $is64) {
    Write-Verdict "Windows 32-битная, а эта сборка программы — только x64. Запустить её здесь нельзя: нужна 64-битная Windows."
}

$win10Minimum = 14393   # Windows 10 1607 — минимум для .NET 8
if ($osBuild -gt 0 -and $osBuild -lt $win10Minimum) {
    Write-Verdict ("Windows слишком старая (" + $osCaption + ", сборка " + $osBuild + "). Программа собрана на .NET 8, ей нужна Windows 10 не старше 1607 (а лучше 1809 и новее) или Windows 11.")
}

# --------------------------------------------------------------- программа ---
Write-Head "Файл программы"

if ([string]::IsNullOrWhiteSpace($Exe)) {
    $candidates = @(
        (Join-Path $PSScriptRoot "Ycuken.exe"),
        (Join-Path (Get-Location).Path "Ycuken.exe")
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { $Exe = (Resolve-Path -LiteralPath $candidate).Path; break }
    }
}

if ([string]::IsNullOrWhiteSpace($Exe) -or -not (Test-Path -LiteralPath $Exe)) {
    Write-Line "Ycuken.exe не найден рядом со скриптом."
    Write-Line "Положите Diag.ps1 в ту же папку, что и Ycuken.exe, или укажите путь: -Exe ""D:\Йцукен\Ycuken.exe"""
    Write-Verdict "Скрипт не нашёл Ycuken.exe — укажите путь к нему ключом -Exe."
}
else {
    $file = Get-Item -LiteralPath $Exe
    $sizeMb = [math]::Round($file.Length / 1MB, 1)
    $expectedMb = 154.9   # размер однофайловой сборки 0.7.x; сильно меньше — копия недописалась

    Write-Line ("Путь:      " + $file.FullName)
    Write-Line ("Размер:    " + $sizeMb + " МБ (ожидается около " + $expectedMb + " МБ)")
    Write-Line ("Изменён:   " + $file.LastWriteTime)
    Write-Line ("Версия:    " + $file.VersionInfo.FileVersion + " / " + $file.VersionInfo.ProductVersion)

    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    Write-Line ("SHA256:    " + $hash)

    if ($sizeMb -lt ($expectedMb * 0.9)) {
        Write-Verdict ("Копия программы неполная: " + $sizeMb + " МБ вместо ~" + $expectedMb + " МБ. Файл не скопировался целиком — перекопируйте его ещё раз (и сверьте SHA256).")
    }

    # Отметка «скачано из интернета» — самая частая причина «молча не запускается».
    $zone = $null
    try {
        $zone = Get-Content -LiteralPath $file.FullName -Stream "Zone.Identifier" -ErrorAction Stop | Out-String
    }
    catch { $zone = $null }

    if ($zone) {
        Write-Line "Отметка «файл из интернета»: есть (Zone.Identifier)"
        Write-Line ("  Содержимое: " + ($zone.Trim() -replace "`r`n", " | "))        Write-Verdict "Файл помечен как скачанный из интернета. Windows и антивирус могут его молча блокировать. Снимите блокировку: ПКМ по Ycuken.exe → Свойства → внизу «Разблокировать» → ОК. Или: Unblock-File .\Ycuken.exe"
    }
    else {
        Write-Line "Отметка «файл из интернета»: нет"
    }

    $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
    Write-Line ("Подпись:   " + $signature.Status + $(if ($signature.SignerCertificate) { " (" + $signature.SignerCertificate.Subject + ")" } else { "" }))
    if ($signature.Status -ne "Valid") {
        Write-Line "  Программа не подписана — так и задумано, но SmartScreen и антивирусы относятся к ней подозрительнее."
    }
}

# --------------------------------------------------------------- запуск ---
Write-Head "Пробная попытка запуска"

if ([string]::IsNullOrWhiteSpace($Exe) -or -not (Test-Path -LiteralPath $Exe)) {
    Write-Line "Пропущено: файл не найден."
}
elseif ($NoLaunch) {
    Write-Line "Пропущено: указан ключ -NoLaunch."
}
else {
    $running = Get-Process -Name "Ycuken" -ErrorAction SilentlyContinue
    if ($running) {
        $pids = ($running | ForEach-Object { $_.Id }) -join ", "
        Write-Line ("Программа уже запущена (PID " + $pids + ").")
        Write-Line "Второй запуск только попросит показать окно первой копии — пробный запуск пропущен."
    }
    else {
        $tempBefore = Test-Path -LiteralPath (Join-Path $env:TEMP ".net\Ycuken")

        $started = Get-Date
        $process = $null
        $launchError = $null
        try {
            $process = Start-Process -FilePath $Exe -WorkingDirectory (Split-Path -Parent $Exe) -PassThru
        }
        catch {
            $launchError = $_.Exception.Message
        }

        if ($launchError) {
            Write-Line ("Запустить не удалось: " + $launchError)
            Write-Verdict ("Windows отказался запускать файл: " + $launchError + ". Обычно это запрет политикой (AppLocker/WDAC), антивирус или повреждённый файл.")
        }
        elseif ($null -eq $process) {
            Write-Line "Процесс не создался, ошибки нет — крайне странно."
            Write-Verdict "Windows не создал процесс и не сообщил причину: чаще всего это блокировка антивирусом или политикой."
        }
        else {
            $windowTitle = ""
            $exitCode = $null
            $deadline = (Get-Date).AddSeconds($WaitSeconds)

            while ((Get-Date) -lt $deadline) {
                Start-Sleep -Milliseconds 300
                $process.Refresh()
                if ($process.HasExited) { $exitCode = $process.ExitCode; break }
                if ($process.MainWindowTitle) { $windowTitle = $process.MainWindowTitle; break }
            }

            $elapsed = [math]::Round(((Get-Date) - $started).TotalSeconds, 1)
            Write-Line ("Прошло:    " + $elapsed + " с")

            if ($null -ne $exitCode) {
                Write-Line ("Процесс завершился сам, код выхода: " + $exitCode)
            }
            elseif ($windowTitle) {
                Write-Line ("Процесс работает, окно: «" + $windowTitle + "»")
            }
            else {
                Write-Line "Процесс работает, но окна не видно (возможно, ещё грузится или живёт в трее)."
            }

            $tempAfter = Test-Path -LiteralPath (Join-Path $env:TEMP ".net\Ycuken")
            Write-Line ("Распаковка .NET в %TEMP%\.net\Ycuken: " + $(if ($tempAfter) { "есть" } else { "нет" }) + $(if (-not $tempBefore -and $tempAfter) { " (создана сейчас)" } else { "" }))

            $boot = Join-Path $env:TEMP "Ycuken-boot.log"
            $appLog = Join-Path $env:LOCALAPPDATA "Ycuken\app.log"
            Write-Line ("Журнал запуска (App ctor): " + $(if (Test-Path -LiteralPath $boot) { "есть" } else { "нет" }))

            if ($null -ne $exitCode -and -not (Test-Path -LiteralPath $boot) -and -not $tempAfter) {
                Write-Verdict "Программа завершилась, не дойдя до собственного кода (нет ни журнала запуска, ни распаковки .NET). Значит, её не пустили снаружи: антивирус, Smart App Control, AppLocker/WDAC или повреждённая копия файла."
            }
            elseif ($null -ne $exitCode -and (Test-Path -LiteralPath $boot) -and -not (Test-Path -LiteralPath $appLog)) {
                Write-Verdict "Программа начала запускаться, но упала до создания окна и не успела записать app.log. Смотрите ниже журнал событий Windows."
            }
        }
    }
}

# ------------------------------------------------------------------ логи ---
Write-Head "Журналы программы"

$bootLog = Join-Path $env:TEMP "Ycuken-boot.log"
if (Test-Path -LiteralPath $bootLog) {
    Write-Line ("-- " + $bootLog + " (последние 5 строк) --")
    Get-Content -LiteralPath $bootLog -Tail 5 -Encoding UTF8 | ForEach-Object { Write-Line ("   " + $_) }
}
else {
    Write-Line ("-- " + $bootLog + ": нет --")
}

# app.log пишется в UTF-8 без BOM: в Windows PowerShell 5.1 Get-Content без -Encoding
# прочитал бы его как ANSI, и русские строки превратились бы в кашу.
$logDir = if ($env:YCUKEN_LOG_DIR) { $env:YCUKEN_LOG_DIR } else { Join-Path $env:LOCALAPPDATA "Ycuken" }
$appLog = Join-Path $logDir "app.log"
if (Test-Path -LiteralPath $appLog) {
    $logInfo = Get-Item -LiteralPath $appLog
    Write-Line ("-- " + $appLog + " (" + $logInfo.Length + " байт, изменён " + $logInfo.LastWriteTime + ", последние 30 строк) --")
    Get-Content -LiteralPath $appLog -Tail 30 -Encoding UTF8 | ForEach-Object { Write-Line ("   " + $_) }
}
else {
    Write-Line ("-- " + $appLog + ": нет --")
}

# --------------------------------------------------------------- события ---
Write-Head "Журнал событий Windows (ошибки за 3 дня)"

$since = (Get-Date).AddDays(-3)
$events = Get-WinEvent -FilterHashtable @{ LogName = "Application"; StartTime = $since } -ErrorAction SilentlyContinue |
    Where-Object {
        ($_.ProviderName -in @(".NET Runtime", "Application Error", "Windows Error Reporting", "Application Hang")) -and
        ($_.Message -match "Ycuken")
    } |
    Select-Object -First 10

if ($events) {
    foreach ($event in $events) {
        Write-Line ("[" + $event.TimeCreated + "] " + $event.ProviderName + " (id " + $event.Id + ")")
        $text = ($event.Message -split "`r?`n" | Select-Object -First 6) -join " / "
        Write-Line ("   " + $text)
    }
    Write-Verdict "В журнале событий есть записи о падении Ycuken — подробности выше; часто причина «не хватает библиотеки» или «исключение в .NET»."
}
else {
    Write-Line "Записей о Ycuken нет."
}

# Политики запуска пишут в собственные журналы — и это лучший след «она не запускается
# и ничего не говорит»: AppLocker и WDAC отказывают без всякого окна.
$policyLogs = @(
    "Microsoft-Windows-AppLocker/EXE and DLL",
    "Microsoft-Windows-AppLocker/MSI and Script",
    "Microsoft-Windows-CodeIntegrity/Operational"
)

foreach ($logName in $policyLogs) {
    $exists = $null
    try { $exists = Get-WinEvent -ListLog $logName -ErrorAction Stop } catch { $exists = $null }
    if (-not $exists) { continue }

    $hits = Get-WinEvent -FilterHashtable @{ LogName = $logName; StartTime = (Get-Date).AddDays(-7) } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -match "Ycuken" } |
        Select-Object -First 5

    if ($hits) {
        Write-Line ("-- " + $logName + " --")
        foreach ($hit in $hits) {
            Write-Line ("[" + $hit.TimeCreated + "] id " + $hit.Id)
            Write-Line ("   " + (($hit.Message -split "`r?`n" | Select-Object -First 4) -join " / "))
        }
        Write-Verdict ("Запуск заблокирован политикой (" + $logName + "): программа не стартовала ни на секунду. Показанные события содержат путь и правило — их и надо предъявить администратору сервера.")
    }
}

# ---------------------------------------------------------------- защита ---
Write-Head "Защита и политики"

$smartControl = $null
$scKey = "HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy"
if (Test-Path $scKey) {
    $scValue = (Get-ItemProperty -Path $scKey -Name "VerifiedAndReputablePolicyState" -ErrorAction SilentlyContinue).VerifiedAndReputablePolicyState
    if ($null -ne $scValue) {
        $smartControl = $scValue
        $state = switch ($scValue) { 0 { "выключен" } 1 { "включён" } 2 { "в режиме оценки" } default { "неизвестно (" + $scValue + ")" } }
        Write-Line ("Smart App Control: " + $state)
        if ($scValue -eq 1) {
            Write-Verdict "Включён Smart App Control — он блокирует неподписанные программы, и обычно молча. Это почти наверняка причина. Отключить: Параметры → Конфиденциальность и защита → Безопасность Windows → Управление приложениями и браузером → Безопасность приложений → Smart App Control. (Отключение необратимо без переустановки Windows.)"
        }
    }
}
if ($null -eq $smartControl) { Write-Line "Smart App Control: сведений нет (на Windows 10 его нет)." }

$srp = "HKLM:\SOFTWARE\Policies\Microsoft\Windows\Safer\CodeIdentifiers"
if (Test-Path $srp) {
    $level = (Get-ItemProperty -Path $srp -ErrorAction SilentlyContinue).DefaultLevel
    $srpText = "уровень по умолчанию: " + $level
    Write-Line ("Правила Software Restriction (SRP): " + $srpText)
    if ($level -eq 0) { Write-Verdict "Включены правила SRP с запретом по умолчанию: программа, запущенная не из «разрешённой» папки, не запустится. Обратитесь к администратору." }
}
else { Write-Line "Правила SRP: не заданы." }

$appLocker = "HKLM:\SOFTWARE\Policies\Microsoft\Windows\SrpV2"
if (Test-Path $appLocker) {
    Write-Line "Политики AppLocker: есть"
    Write-Verdict "На компьютере заданы политики AppLocker. Они могут запрещать запуск программ из «неразрешённых» папок и из %TEMP% — а однофайловая сборка программы распаковывает себя именно туда. Обратитесь к администратору или попросите сборку папкой (без распаковки)."
}
else { Write-Line "Политики AppLocker: не заданы." }

$ciPolicies = Get-ChildItem "C:\Windows\System32\CodeIntegrity\CiPolicies\Active" -File -ErrorAction SilentlyContinue
Write-Line ("Политики целостности кода (WDAC): " + $(if ($ciPolicies) { $ciPolicies.Count.ToString() + " шт." } else { "нет" }))
if ($ciPolicies) { Write-Verdict "На компьютере действует WDAC (политика контроля целостности кода). Она может запрещать неподписанный код и запуск из %TEMP%." }

$defender = Get-MpComputerStatus -ErrorAction SilentlyContinue
if ($defender) {
    Write-Line ("Microsoft Defender: " + $(if ($defender.AntivirusEnabled) { "включён" } else { "выключен" }) + ", защита в реальном времени: " + $(if ($defender.RealTimeProtectionEnabled) { "включена" } else { "выключена" }))
    $threats = Get-MpThreatDetection -ErrorAction SilentlyContinue | Where-Object { $_.Resources -match "Ycuken" } | Select-Object -First 5
    if ($threats) {
        foreach ($threat in $threats) {
            Write-Line ("  Найдено: " + $threat.ThreatID + " " + $threat.InitialDetectionTime + " " + ($threat.Resources -join ", "))
        }
        Write-Verdict "Defender обнаружил Ycuken.exe и, скорее всего, удалил или заблокировал его. Проверьте «Защитник Windows → Журнал защиты» и добавьте папку в исключения."
    }
}
else {
    Write-Line "Microsoft Defender: сведений нет (возможно, стоит сторонний антивирус)."
}

$otherAv = Get-CimInstance -Namespace "root\SecurityCenter2" -ClassName AntiVirusProduct -ErrorAction SilentlyContinue
if ($otherAv) {
    foreach ($av in $otherAv) { Write-Line ("Антивирус: " + $av.displayName) }
}

# ---------------------------------------------------------------- прочее ---
Write-Head "Прочее"

$tempWritable = $false
try {
    $probe = Join-Path $env:TEMP ("ycuken-write-" + [guid]::NewGuid().ToString("N") + ".tmp")
    Set-Content -LiteralPath $probe -Value "ok" -ErrorAction Stop
    $tempWritable = Test-Path -LiteralPath $probe
    Remove-Item -LiteralPath $probe -Force -ErrorAction SilentlyContinue
}
catch { $tempWritable = $false }
Write-Line ("%TEMP%:    " + $env:TEMP + " — " + $(if ($tempWritable) { "запись разрешена" } else { "ЗАПИСЬ ЗАПРЕЩЕНА" }))
if (-not $tempWritable) {
    Write-Verdict "В %TEMP% нельзя писать. Однофайловая сборка распаковывает туда свои библиотеки, поэтому программа не стартует. Нужна сборка папкой (без однофайловой упаковки) или исправление прав/переменной TEMP."
}

$netDesktop = Get-ChildItem "C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App" -ErrorAction SilentlyContinue |
    Select-Object -ExpandProperty Name
if ($netDesktop) {
    Write-Line ("Установленная .NET (для справки): " + (($netDesktop) -join ", "))
}
else {
    Write-Line "Установленная .NET (для справки): не найдена"
}
Write-Line "Примечание: программа собрана самодостаточной (self-contained) — .NET ей не нужен."

# --------------------------------------------------------------- отчёт ---
Write-Head "КОРОТКО"

if ($script:Verdicts.Count -eq 0) {
    Write-Line "Прямой причины в собранных данных не видно. Отправьте отчёт — посмотрим по журналам."
    Write-Verdict "Ничего явного не нашли; нужен отчёт целиком."
}
else {
    $index = 0
    foreach ($verdict in $script:Verdicts) {
        $index++
        Write-Line ($index.ToString() + ") " + $verdict)
    }
}

$reportDir = $PSScriptRoot
if (-not $reportDir) { $reportDir = (Get-Location).Path }

$reportPath = Join-Path $reportDir ("Ycuken-diag-" + $env:COMPUTERNAME + "-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".txt")
try {
    Set-Content -LiteralPath $reportPath -Value ($script:Report -join "`r`n") -Encoding UTF8 -ErrorAction Stop
}
catch {
    $reportPath = Join-Path $env:TEMP ("Ycuken-diag-" + $env:COMPUTERNAME + "-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".txt")
    try { Set-Content -LiteralPath $reportPath -Value ($script:Report -join "`r`n") -Encoding UTF8 -ErrorAction Stop } catch { $reportPath = "" }
}

Write-Line ""
if ($reportPath) { Write-Line ("Отчёт сохранён: " + $reportPath) }
Write-Host ""
Write-Host "Готово. Отчёт можно отправить разработчику."
