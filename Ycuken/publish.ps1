# Выкладывает Йцукен на GitHub: репозиторий с исходниками, релиз с файлами,
# страницу проекта на GitHub Pages. Один запуск — и ссылка готова.
#
#   $env:GITHUB_TOKEN = 'github_pat_...'
#   pwsh -File Ycuken\publish.ps1
#
#   pwsh -File Ycuken\publish.ps1 -DryRun          # показать, что будет сделано
#   pwsh -File Ycuken\publish.ps1 -Owner misha -Repo ycuken -License MIT -SkipPages
#
# Токен нужен fine-grained, права: Contents (read/write), Pages (read/write),
# Administration (read/write) — на создание репозитория и включение Pages.
# Ничего не перестраивает: публикуются уже собранные файлы из корня репозитория.

param(
    [string]$Token = $env:GITHUB_TOKEN,
    [string]$Owner,
    [string]$Repo = 'ycuken',
    [string]$License = 'MIT',
    [string]$Description = 'Автопереключатель раскладки RU/EN для Windows: набрали «ghbdtn» — печатается «привет»',
    [switch]$DryRun,
    [switch]$Stage,
    [switch]$SkipPages
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$api = 'https://api.github.com'

if (-not $DryRun -and -not $Stage -and -not $Token) {
    throw 'Нужен токен: $env:GITHUB_TOKEN или -Token. Для просмотра плана — -DryRun, для папки — -Stage.'
}

# --- версия и файлы релиза ----------------------------------------------------
$project = Join-Path $root 'Ycuken\Ycuken.csproj'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'В Ycuken.csproj не найдена <Version>' }

$releaseFiles = @(
    (Join-Path $root "Ycuken-$version.exe"),
    (Join-Path $root "Ycuken-$version-portable.zip"),
    (Join-Path $root "Ycuken-$version.sha256.txt")
)
foreach ($f in $releaseFiles) {
    if (-not (Test-Path -LiteralPath $f)) { throw "Нет файла релиза: $f (сначала pack.ps1)" }
}

Write-Host "Йцукен $version → github.com/$(if ($Owner) { $Owner } else { '<вы>' })/$Repo" -ForegroundColor Cyan

# --- что кладём в репозиторий -------------------------------------------------
$licenseText = switch ($License.ToUpperInvariant()) {
    'MIT' { @"
MIT License

Copyright (c) 2026 Михаил Кондратьев при участии DeepSeek

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
"@ }
    default { throw "Лицензия «$License» не поддерживается скриптом (есть MIT)" }
}

$ignoreText = @'
# сборка
bin/
obj/
*.user
.vs/

# локальная сборка релиза
.tmp/
*.zip
*.exe
*.pdb
'@

$ownerForLinks = if ($Owner) { $Owner } else { 'OWNER' }
$repoUrl = "https://github.com/$ownerForLinks/$Repo"

# Страница подставляет настоящие ссылки при публикации.
$pageHtml = Get-Content (Join-Path $root 'docs\index.html') -Raw -Encoding UTF8
$pageHtml = $pageHtml.Replace('__REPO__', $repoUrl).
    Replace('__LATEST__', "$repoUrl/releases/latest").
    Replace('__RELEASES__', "$repoUrl/releases").
    Replace('__ISSUES__', "$repoUrl/issues")

# path в репозитории → содержимое (строка или байты)
$files = [ordered]@{}
$files['README.md'] = Get-Content (Join-Path $root 'Ycuken\README.md') -Raw -Encoding UTF8
$files['LICENSE'] = $licenseText
$files['.gitignore'] = $ignoreText
$files['.gitattributes'] = "* text=auto`n*.png binary`n*.ico binary`n*.exe binary`n*.zip binary`n"
$files['docs/index.html'] = $pageHtml

foreach ($dir in @('Ycuken', 'Tools')) {
    Get-ChildItem (Join-Path $root $dir) -Recurse -File |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
        ForEach-Object { $files[$_.FullName.Substring($root.Length + 1).Replace('\', '/')] = [IO.File]::ReadAllBytes($_.FullName) }
}

$shots = Join-Path $root '.tmp\shots'
if (Test-Path $shots) {
    Get-ChildItem $shots -File -Filter '*.png' | ForEach-Object {
        $files["docs/screens/$($_.Name)"] = [IO.File]::ReadAllBytes($_.FullName)
    }
}

$notes = Get-Content (Join-Path $root "Ycuken\release-notes-$version.md") -Raw -Encoding UTF8
$sums = (Get-Content (Join-Path $root "Ycuken-$version.sha256.txt") -Raw -Encoding UTF8).Trim()
$notes = $notes.Replace('{{SHA256}}', $sums)

Write-Host ("  файлов в репозиторий: {0}, из них страниц: {1}" -f $files.Count, ($files.Keys | Where-Object { $_ -like 'docs/*' }).Count)

if ($DryRun) {
    Write-Host ''
    Write-Host 'План (ничего не отправлено):' -ForegroundColor Yellow
    Write-Host "  репозиторий   $repoUrl"
    Write-Host "  лицензия      $License"
    Write-Host "  релиз         v$version + $($releaseFiles.Count) файла"
    Write-Host "  страница      $(if ($SkipPages) { 'не включаем' } else { "https://$ownerForLinks.github.io/$Repo/" })"
    $files.Keys | Sort-Object | ForEach-Object { Write-Host "    $_" }
    return
}

# --- готовая папка репозитория (для выкладки вручную, через браузер) ----------
if ($Stage) {
    $stageDir = Join-Path $root '.tmp\repo'
    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
    foreach ($path in $files.Keys) {
        $target = Join-Path $stageDir $path.Replace('/', '\')
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        $content = $files[$path]
        if ($content -is [byte[]]) { [IO.File]::WriteAllBytes($target, $content) }
        else { [IO.File]::WriteAllText($target, [string]$content, (New-Object Text.UTF8Encoding($false))) }
    }
    Copy-Item (Join-Path $root "Ycuken\release-notes-$version.md") (Join-Path $stageDir "release-notes-$version.md")
    Write-Host ''
    Write-Host "Папка готова: $stageDir" -ForegroundColor Green
    Write-Host '  Как выложить вручную: github.com → New repository → имя ycuken → Create;'
    Write-Host '  затем «uploading an existing file» и перетащите ВСЁ содержимое этой папки,'
    Write-Host '  потом Releases → Draft a new release → тег v' -NoNewline
    Write-Host "$version, приложить exe, zip и sha256.txt."
    if (-not $Token) { return }
}

# --- HTTP-помощники -----------------------------------------------------------
$headers = @{
    Authorization          = "Bearer $Token"
    Accept                 = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
    'User-Agent'           = 'ycuken-publish'
}

function Invoke-GitHub {
    param(
        [string]$Method,
        [string]$Path,
        $Body,
        [switch]$AllowMissing
    )

    $uri = if ($Path -like 'http*') { $Path } else { "$api$Path" }
    $request = @{ Uri = $uri; Method = $Method; Headers = $headers }
    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 12 -Compress
        $request.Body = [Text.Encoding]::UTF8.GetBytes($json)
        $request.ContentType = 'application/json; charset=utf-8'
    }

    try {
        $answer = Invoke-RestMethod @request
        return $answer
    }
    catch {
        $status = $null
        try { $status = [int]$_.Exception.Response.StatusCode } catch { }
        if ($AllowMissing -and ($status -eq 404 -or $status -eq 409)) { return $null }
        $detail = ''
        try {
            $reader = New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())
            $detail = $reader.ReadToEnd()
            $reader.Close()
        }
        catch { }
        throw "GitHub $Method $Path → $status $detail"
    }
}

# --- 1. кто мы ---------------------------------------------------------------
$me = Invoke-GitHub -Method GET -Path '/user'
if (-not $Owner) { $Owner = $me.login }
Write-Host "  аккаунт: $($me.login)" -ForegroundColor Gray

# --- 2. репозиторий ----------------------------------------------------------
$repoInfo = Invoke-GitHub -Method GET -Path "/repos/$Owner/$Repo" -AllowMissing

if ($repoInfo) {
    Write-Host '  репозиторий уже есть — обновляем содержимое' -ForegroundColor Gray
}
else {
    Write-Host '  создаём репозиторий...' -ForegroundColor Gray
    $repoInfo = Invoke-GitHub -Method POST -Path '/user/repos' -Body @{
        name        = $Repo
        description = $Description
        homepage    = if ($SkipPages) { '' } else { "https://$Owner.github.io/$Repo/" }
        private     = $false
        has_issues  = $true
        has_wiki    = $false
        auto_init   = $false
    }
}

$branch = if ($repoInfo.default_branch) { $repoInfo.default_branch } else { 'main' }
if ($branch -ne 'main' -and $branch -ne 'master') { $branch = 'main' }

# --- 3. коммит со всеми файлами (Git Data API: один коммит, без git) ----------
Write-Host '  загружаем файлы...' -ForegroundColor Gray
$tree = New-Object System.Collections.ArrayList
$n = 0
foreach ($path in $files.Keys) {
    $content = $files[$path]
    $bytes = if ($content -is [byte[]]) { $content } else { [Text.Encoding]::UTF8.GetBytes([string]$content) }
    $blob = Invoke-GitHub -Method POST -Path "/repos/$Owner/$Repo/git/blobs" -Body @{
        content  = [Convert]::ToBase64String($bytes)
        encoding = 'base64'
    }
    [void]$tree.Add(@{ path = $path; mode = '100644'; type = 'blob'; sha = $blob.sha })
    $n++
    if ($n % 15 -eq 0) { Write-Host "    $n / $($files.Count)" -ForegroundColor DarkGray }
}

$newTree = Invoke-GitHub -Method POST -Path "/repos/$Owner/$Repo/git/trees" -Body @{ tree = $tree }

$headRef = Invoke-GitHub -Method GET -Path "/repos/$Owner/$Repo/git/ref/heads/$branch" -AllowMissing
$parents = @()
if ($headRef) { $parents = @($headRef.object.sha) }

$commit = Invoke-GitHub -Method POST -Path "/repos/$Owner/$Repo/git/commits" -Body @{
    message = "Йцукен $version"
    tree    = $newTree.sha
    parents = $parents
}

if ($headRef) {
    Invoke-GitHub -Method PATCH -Path "/repos/$Owner/$Repo/git/refs/heads/$branch" -Body @{ sha = $commit.sha; force = $true } | Out-Null
}
else {
    Invoke-GitHub -Method POST -Path "/repos/$Owner/$Repo/git/refs" -Body @{ ref = "refs/heads/$branch"; sha = $commit.sha } | Out-Null
}
Write-Host "  коммит $($commit.sha.Substring(0,7)) в $branch" -ForegroundColor Gray

# --- 4. релиз с файлами ------------------------------------------------------
Write-Host '  создаём релиз...' -ForegroundColor Gray
$tag = "v$version"
$release = Invoke-GitHub -Method GET -Path "/repos/$Owner/$Repo/releases/tags/$tag" -AllowMissing
if ($release) {
    $release = Invoke-GitHub -Method PATCH -Path "/repos/$Owner/$Repo/releases/$($release.id)" -Body @{
        name = "Йцукен $version"; body = $notes; draft = $false
    }
}
else {
    $release = Invoke-GitHub -Method POST -Path "/repos/$Owner/$Repo/releases" -Body @{
        tag_name               = $tag
        target_commitish       = $branch
        name                   = "Йцукен $version"
        body                   = $notes
        draft                  = $false
        prerelease             = $false
        generate_release_notes = $false
    }
}

$existing = @{}
if ($release.assets) { $release.assets | ForEach-Object { $existing[$_.name] = $true } }

foreach ($file in $releaseFiles) {
    $name = Split-Path -Leaf $file
    if ($existing.ContainsKey($name)) {
        Write-Host "    $name уже приложен — пропускаем" -ForegroundColor DarkGray
        continue
    }
    Write-Host "    загружаем $name ($([math]::Round((Get-Item $file).Length / 1MB, 1)) МБ)..." -ForegroundColor Gray
    $url = "https://uploads.github.com/repos/$Owner/$Repo/releases/$($release.id)/assets?name=$([uri]::EscapeDataString($name))"
    $out = & curl.exe -sS --max-time 3600 -X POST `
        -H "Authorization: Bearer $Token" `
        -H 'Accept: application/vnd.github+json' `
        -H 'Content-Type: application/octet-stream' `
        --data-binary "@$file" $url 2>&1
    if ($LASTEXITCODE -ne 0) { throw "не удалось загрузить $name : $out" }
    $answer = ($out | Out-String).Trim() | ConvertFrom-Json
    if (-not $answer.browser_download_url) { throw "GitHub не принял $name : $answer" }
    Write-Host "      $($answer.browser_download_url)" -ForegroundColor DarkGray
}

# --- 5. страница проекта -----------------------------------------------------
if (-not $SkipPages) {
    Write-Host '  включаем GitHub Pages...' -ForegroundColor Gray
    $pages = Invoke-GitHub -Method GET -Path "/repos/$Owner/$Repo/pages" -AllowMissing
    $wanted = @{ source = @{ branch = $branch; path = '/docs' } }
    if ($pages) {
        Invoke-GitHub -Method PUT -Path "/repos/$Owner/$Repo/pages" -Body $wanted | Out-Null
    }
    else {
        Invoke-GitHub -Method POST -Path "/repos/$Owner/$Repo/pages" -Body $wanted | Out-Null
    }
}

# --- итог --------------------------------------------------------------------
Write-Host ''
Write-Host "Готово: Йцукен $version" -ForegroundColor Green
Write-Host "  репозиторий  $repoUrl"
Write-Host "  релиз        $repoUrl/releases/latest"
Write-Host "  файл         $repoUrl/releases/latest/download/Ycuken-$version.exe"
if (-not $SkipPages) {
    Write-Host "  страница     https://$Owner.github.io/$Repo/  (первая сборка ~1 минута)"
}
