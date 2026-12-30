param(
    [string]$GameDir = 'E:\steam\steamapps\common\Probably Stolen',
    [string]$LocalEngineArchive,
    [string]$LanguagePacksDir
)

$ErrorActionPreference = 'Stop'
$stage = Join-Path $PSScriptRoot 'artifacts\TestProfile\Mods'
$sources = [ordered]@{
    TranslationPilot = Join-Path $PSScriptRoot 'src\TranslationPilot'
    TranslationFixture = Join-Path $PSScriptRoot 'fixtures\TranslationFixture'
}

foreach ($modName in $sources.Keys) {
    $source = $sources[$modName]
    $project = Join-Path $source "$modName.csproj"
    dotnet build $project -c Release --nologo "-p:GameDir=$GameDir" -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $modName" }
}

foreach ($modName in $sources.Keys) {
    $source = $sources[$modName]
    $destination = Join-Path $stage $modName
    $localization = Join-Path $destination 'Localization'
    New-Item -ItemType Directory -Force -Path $localization | Out-Null
    $assembly = Join-Path $source "bin\Release\netstandard2.1\$modName.dll"
    Copy-Item -LiteralPath $assembly,(Join-Path $source 'manifest.xml') -Destination $destination
    Copy-Item -LiteralPath (Join-Path $source 'Localization\en.csv'),(Join-Path $source 'Localization\zh.csv') -Destination $localization
}

$checks = Join-Path $PSScriptRoot 'tests\TranslationOverlayChecks\TranslationOverlayChecks.csproj'
dotnet run --project $checks -c Release "-p:GameDir=$GameDir" -p:NuGetAudit=false -- $stage
if ($LASTEXITCODE -ne 0) { throw 'Translation overlay checks failed.' }

Write-Output "Staged mod folders: $stage"

$companion = Join-Path (Split-Path -Parent $stage) 'GesvdTranslationEngine'
if ($LocalEngineArchive) {
    $archivePath = (Resolve-Path -LiteralPath $LocalEngineArchive).Path
    if (-not $LanguagePacksDir) {
        $LanguagePacksDir = Join-Path (Split-Path -Parent (Split-Path -Parent $archivePath)) 'LanguagePacks'
    }
    $expectedHash = ((Get-Content -LiteralPath "$archivePath.sha256" -Raw).Trim() -split '\s+')[0]
    if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'The LibreTranslate release archive does not match its SHA-256 file.'
    }

    $engineRoot = [System.IO.Path]::GetFullPath((Join-Path $companion 'LocalEngine'))
    $prefix = 'RimLingo/LocalEngine/'
    $archive = [System.IO.Compression.ZipFile]::OpenRead($archivePath)
    try {
        if (-not $archive.GetEntry($prefix + 'runtime/python.exe') -or -not $archive.GetEntry($prefix + 'sources.zip')) {
            throw 'The archive does not contain the complete RimLingo local engine release.'
        }
        foreach ($entry in $archive.Entries) {
            if (-not $entry.Name -or -not $entry.FullName.StartsWith($prefix, [StringComparison]::Ordinal)) { continue }
            $destination = [System.IO.Path]::GetFullPath((Join-Path $engineRoot $entry.FullName.Substring($prefix.Length)))
            if (-not $destination.StartsWith($engineRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw "Unexpected local engine archive entry: $($entry.FullName)"
            }
            [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($destination))
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination, $true)
        }
    } finally {
        $archive.Dispose()
    }
}

if ($LanguagePacksDir) {
    & (Join-Path $PSScriptRoot 'engine\Stage-LanguageModels.ps1') -LanguagePacksDir $LanguagePacksDir -EngineRoot (Join-Path $companion 'LocalEngine')
}

if (Test-Path -LiteralPath (Join-Path $companion 'LocalEngine\READY.json') -PathType Leaf) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'engine\Start-LocalEngine.cmd'),(Join-Path $PSScriptRoot 'engine\StartLocalEngine.py') -Destination $companion -Force
    Write-Output "Staged local LibreTranslate companion: $companion"
}
