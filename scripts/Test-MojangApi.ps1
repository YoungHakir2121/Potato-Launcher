$ErrorActionPreference = 'Stop'
$manifestUri = 'https://piston-meta.mojang.com/mc/game/version_manifest_v2.json'
Write-Host "Checking Mojang version manifest: $manifestUri"
$response = Invoke-WebRequest -Uri $manifestUri -UseBasicParsing -TimeoutSec 30
if ($response.StatusCode -ne 200) { throw "Manifest HTTP status: $($response.StatusCode)" }
$manifest = $response.Content | ConvertFrom-Json
if (!$manifest.latest -or !$manifest.versions -or $manifest.versions.Count -lt 100) {
    throw 'Manifest v2 schema is missing latest/versions or contains unexpectedly few versions.'
}
$ids = @{}
foreach ($entry in $manifest.versions) {
    if ([string]::IsNullOrWhiteSpace($entry.id) -or $ids.ContainsKey($entry.id)) {
        throw "Empty or duplicate version ID: $($entry.id)"
    }
    $ids[$entry.id] = $true
    if ($entry.url -notmatch '^https://(piston-meta|launchermeta)\.mojang\.com/') {
        throw "Unexpected metadata URL for $($entry.id): $($entry.url)"
    }
    if ($entry.sha1 -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Invalid manifest SHA-1 for $($entry.id)"
    }
}
Write-Host "Manifest OK: $($manifest.versions.Count) versions; latest release $($manifest.latest.release); snapshot $($manifest.latest.snapshot)"

$targets = @()
$latestRelease = $manifest.versions | Where-Object { $_.id -eq $manifest.latest.release } | Select-Object -First 1
if (!$latestRelease) { throw 'Latest release ID is not present in the manifest.' }
$targets += $latestRelease
$beta173 = $manifest.versions | Where-Object { $_.id -eq 'b1.7.3' } | Select-Object -First 1
if (!$beta173) { throw 'Expected historical Beta version b1.7.3 is missing from Mojang manifest.' }
$targets += $beta173

foreach ($entry in $targets) {
    Write-Host "Checking metadata for $($entry.id)"
    $metaResponse = Invoke-WebRequest -Uri $entry.url -UseBasicParsing -TimeoutSec 30
    if ($metaResponse.StatusCode -ne 200) { throw "Metadata HTTP status for $($entry.id): $($metaResponse.StatusCode)" }
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($metaResponse.Content)
    $sha = [System.Security.Cryptography.SHA1]::Create()
    try { $actual = ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
    if ($actual -ne $entry.sha1.ToLowerInvariant()) {
        throw "Metadata SHA-1 mismatch for $($entry.id): expected $($entry.sha1), got $actual"
    }
    $meta = $metaResponse.Content | ConvertFrom-Json
    if ($meta.id -ne $entry.id) { throw "Metadata ID mismatch: expected $($entry.id), got $($meta.id)" }
    $client = $meta.downloads.client
    if (!$client) { $client = $meta.mainJar.downloads.artifact }
    if (!$client -or $client.url -notmatch '^https://' -or $client.sha1 -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Client download descriptor is incomplete for $($entry.id)"
    }
    if ($meta.assetIndex) {
        if ($meta.assetIndex.url -notmatch '^https://' -or $meta.assetIndex.sha1 -notmatch '^[0-9a-fA-F]{40}
}
Write-Host 'Mojang metadata API smoke test passed.'
 -or
            $meta.assetIndex.id -notmatch '^[A-Za-z0-9._-]{1,64}
}
Write-Host 'Mojang metadata API smoke test passed.'
) {
            throw "Asset index descriptor is invalid for $($entry.id)"
        }
        $indexResponse = Invoke-WebRequest -Uri $meta.assetIndex.url -UseBasicParsing -TimeoutSec 30
        $indexBytes = [System.Text.Encoding]::UTF8.GetBytes($indexResponse.Content)
        $indexSha = [System.Security.Cryptography.SHA1]::Create()
        try { $indexActual = ([BitConverter]::ToString($indexSha.ComputeHash($indexBytes))).Replace('-', '').ToLowerInvariant() }
        finally { $indexSha.Dispose() }
        if ($indexActual -ne $meta.assetIndex.sha1.ToLowerInvariant()) {
            throw "Asset index SHA-1 mismatch for $($entry.id)"
        }
        $index = $indexResponse.Content | ConvertFrom-Json
        if (!$index.objects) { throw "Asset index has no objects for $($entry.id)" }
        foreach ($asset in ($index.objects.PSObject.Properties | Select-Object -First 10)) {
            if ($asset.Value.hash -notmatch '^[0-9a-fA-F]{40}
}
Write-Host 'Mojang metadata API smoke test passed.'
 -or $asset.Value.size -lt 0) {
                throw "Invalid asset object descriptor in $($entry.id): $($asset.Name)"
            }
        }
    }
    foreach ($library in $meta.libraries) {
        if ($library.downloads.artifact) {
            $artifact = $library.downloads.artifact
            if ($artifact.url -notmatch '^https://' -or $artifact.path -match '(^/|(^|/)\.\.?(/|$)|\\)' -or
                $artifact.sha1 -notmatch '^[0-9a-fA-F]{40}
}
Write-Host 'Mojang metadata API smoke test passed.'
) {
                throw "Invalid library artifact descriptor in $($entry.id): $($library.name)"
            }
        }
        foreach ($rule in $library.rules) {
            if ($rule.action -notin @('allow', 'disallow')) { throw "Invalid library rule action in $($entry.id)" }
        }
    }
    Write-Host "OK $($entry.id): metadata, asset index, sample objects and library descriptors verified."
}
Write-Host 'Mojang metadata API smoke test passed.'
