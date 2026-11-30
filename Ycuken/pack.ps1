# Собирает релиз целиком: автономный exe, портативную папку и zip.
#
#   pwsh -File Ycuken\pack.ps1                 # версия из Ycuken.csproj
#   pwsh -File Ycuken\pack.ps1 -SkipPublish    # только упаковать уже собранное
#
# Результат — в корне репозитория:
#   Ycuken-<версия>.exe                 (один файл, ничего не требует)
#   Ycuken-<версия>-portable.zip        (папка целиком, для «распаковал и запустил»)
# и рядом — файл с контрольными суммами SHA-256.

param(
    [string]$Configuration = 'Release',
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path          # .../Ycuken
$repo = Split-Path -Parent $root                                  # корень репозитория
$project = Join-Path $root 'Ycuken.csproj'

# Версия — из csproj, чтобы окно, свойства файла и имя архива не разъезжались.
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'В Ycuken.csproj не найдена <Version>' }

Write-Host "Йцукен ${version}: сборка" -ForegroundColor Cyan

$dotnetRoot = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
if (Test-Path $dotnetRoot) {
    $env:DOTNET_ROOT = $dotnetRoot
    $env:PATH = "$dotnetRoot;$env:PATH"
}

$singleDir = Join-Path $repo '.tmp\publish-single'
$portableDir = Join-Path $repo '.tmp\publish-portable'
$stageDir = Join-Path $repo '.tmp\stage'
$packageName = "Ycuken-$version"

if (-not $SkipPublish) {
    foreach ($dir in @($singleDir, $portableDir, $stageDir)) {
        if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    }

    Write-Host '  автономный exe...' -ForegroundColor Gray
    dotnet publish $project -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $singleDir | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (single file) завершился с ошибкой' }

    Write-Host '  портативная папка...' -ForegroundColor Gray
    dotnet publish $project -c $Configuration -r win-x64 --self-contained true `
        -p:DebugType=None -o $portableDir | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (portable) завершился с ошибкой' }
}

# --- Один файл -----------------------------------------------------------------
$exeSource = Join-Path $singleDir 'Ycuken.exe'
if (-not (Test-Path $exeSource)) { throw "Нет собранного exe: $exeSource" }

$exeTarget = Join-Path $repo "Ycuken-$version.exe"
if (Test-Path $exeTarget) { Remove-Item $exeTarget -Force }
Copy-Item $exeSource $exeTarget

# --- Портативная папка и архив ------------------------------------------------
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
$stagePackage = Join-Path $stageDir $packageName
New-Item -ItemType Directory -Path $stagePackage -Force | Out-Null

Copy-Item (Join-Path $portableDir '*') $stagePackage -Recurse -Force

# Отладочные файлы в поставку не нужны.
Get-ChildItem $stagePackage -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

$readmeSource = Join-Path $root 'PACKAGE-README.txt'
if (Test-Path $readmeSource) {
    $text = (Get-Content $readmeSource -Raw -Encoding UTF8) -replace '\{\{VERSION\}\}', $version
    $readmeTarget = Join-Path $stagePackage 'ЧИТАЙ-МЕНЯ.txt'
    [IO.File]::WriteAllText($readmeTarget, $text, (New-Object Text.UTF8Encoding($true)))
}

$zipTarget = Join-Path $repo "Ycuken-$version-portable.zip"
if (Test-Path $zipTarget) { Remove-Item $zipTarget -Force }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stagePackage, $zipTarget,
    [IO.Compression.CompressionLevel]::Optimal, $true)

# --- Проверка и контрольные суммы ---------------------------------------------
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($zipTarget)
try {
    $entry = $zip.Entries | Where-Object { $_.FullName -like '*ЧИТАЙ-МЕНЯ.txt' }
    if (-not $entry) { throw 'В архиве нет «ЧИТАЙ-МЕНЯ.txt»' }
    if (-not ($zip.Entries | Where-Object { $_.FullName -like '*Ycuken.exe' })) {
        throw 'В архиве нет Ycuken.exe'
    }

    $reader = New-Object IO.StreamReader($entry.Open())
    try { $inside = $reader.ReadToEnd() } finally { $reader.Close() }
    if ($inside -notmatch [regex]::Escape($version)) { throw 'В архиве старая версия в «ЧИТАЙ-МЕНЯ.txt»' }
}
finally { $zip.Dispose() }

$sums = foreach ($file in @($exeTarget, $zipTarget)) {
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash
    $size = [math]::Round((Get-Item $file).Length / 1MB, 1)
    "$hash  $(Split-Path $file -Leaf)  ($size МБ)"
}

$sumsFile = Join-Path $repo "Ycuken-$version.sha256.txt"
[IO.File]::WriteAllLines($sumsFile, $sums, (New-Object Text.UTF8Encoding($true)))

Write-Host ''
Write-Host "Готово: ${version}" -ForegroundColor Green
$sums | ForEach-Object { Write-Host "  $_" }
Write-Host "  суммы: $(Split-Path $sumsFile -Leaf)"
