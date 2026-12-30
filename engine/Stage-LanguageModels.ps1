param(
    [Parameter(Mandatory)][string]$LanguagePacksDir,
    [Parameter(Mandatory)][string]$EngineRoot
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $EngineRoot).Path)
if (-not (Test-Path -LiteralPath (Join-Path $root 'READY.json') -PathType Leaf)) {
    throw 'Stage the base LibreTranslate companion before adding the integrated models.'
}

$languages = [ordered]@{
    ChineseSimplified = 'zh'
    French = 'fr'
    German = 'de'
    Japanese = 'ja'
    Korean = 'ko'
    Portuguese = 'pt'
    Russian = 'ru'
    Spanish = 'es'
}

$archives = foreach ($language in $languages.Keys) {
    $path = Join-Path $LanguagePacksDir "RimLingo-v1.4.0-$language.zip"
    $expectedHash = ((Get-Content -LiteralPath "$path.sha256" -Raw).Trim() -split '\s+')[0]
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expectedHash) {
        throw "The language model archive does not match its SHA-256 file: $path"
    }

    [pscustomobject]@{ Language = $language; Path = $path }
}

foreach ($item in $archives) {
    $prefix = "RimLingo-Language-$($item.Language)/"
    $zip = [IO.Compression.ZipFile]::OpenRead($item.Path)
    try {
        if (-not $zip.GetEntry($prefix + 'manifest.json') -or -not $zip.GetEntry($prefix + 'licenses/CC-BY-4.0.txt')) {
            throw "The model manifest or license is missing: $($item.Path)"
        }

        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name -or -not $entry.FullName.StartsWith($prefix, [StringComparison]::Ordinal)) { continue }
            $relative = $entry.FullName.Substring($prefix.Length)
            if (-not $relative.StartsWith('models/packages/', [StringComparison]::Ordinal)) {
                if ($relative -notin @('manifest.json', 'README.md', 'README.zh-CN.md') -and
                    -not $relative.StartsWith('licenses/', [StringComparison]::Ordinal)) { continue }
                $relative = "model-notices/$($item.Language)/$relative"
            }

            $destination = [IO.Path]::GetFullPath((Join-Path $root $relative))
            if (-not $destination.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw "Unexpected archive entry: $($entry.FullName)"
            }
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination, $true)
        }
    } finally {
        $zip.Dispose()
    }
}

$packages = Join-Path $root 'models\packages'
$directions = @(Get-ChildItem -LiteralPath $packages -Directory | ForEach-Object {
    $metadata = Get-Content -LiteralPath (Join-Path $_.FullName 'metadata.json') -Raw | ConvertFrom-Json
    if (-not (Test-Path -LiteralPath (Join-Path $_.FullName 'model\model.bin') -PathType Leaf)) {
        throw "Missing model weights: $($_.Name)"
    }
    "$($metadata.from_code)>$($metadata.to_code)"
})

foreach ($code in $languages.Values) {
    if ("en>$code" -notin $directions -or "$code>en" -notin $directions) {
        throw "The integrated companion is missing a direction for $code."
    }
}
Write-Output "Verified integrated English routes for $($languages.Values -join ', ')."
