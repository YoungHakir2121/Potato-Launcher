$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

Add-Type -Path (Join-Path $repoRoot 'legacy/0.61/PotatoLauncher/Services/LaunchRuleEvaluator.cs')
Add-Type -Path (Join-Path $repoRoot 'legacy/0.61/PotatoLauncher/Services/ProcessArgumentEscaping.cs')

function Assert-Equal([string]$name, $expected, $actual) {
    if ($expected -cne $actual) {
        throw "$name failed. Expected=[$expected] Actual=[$actual]"
    }
}

function New-ObjectMap {
    $result = New-Object 'System.Collections.Generic.Dictionary[string,object]'
    return ,$result
}

function New-Rule([string]$action, $os, $features) {
    $rule = New-ObjectMap
    $rule.Add('action', $action)
    if ($null -ne $os) { $rule.Add('os', $os) }
    if ($null -ne $features) { $rule.Add('features', $features) }
    return ,$rule
}

function New-MetadataItem($rules) {
    $item = New-ObjectMap
    $item.Add('rules', $rules)
    return ,$item
}

$noRules = New-ObjectMap
if (-not [PotatoLauncher.Services.LaunchRuleEvaluator]::IsAllowed(
    $noRules, 'windows', 'x86_64', '10.0.19045',
    (New-Object 'System.Collections.Generic.Dictionary[string,bool]'), $true)) {
    throw 'An entry without rules must be allowed.'
}

$malformedRules = New-ObjectMap
$malformedRules.Add('rules', 'not-an-array')
if ([PotatoLauncher.Services.LaunchRuleEvaluator]::IsAllowed(
    $malformedRules, 'windows', 'x86_64', '10.0.19045',
    (New-Object 'System.Collections.Generic.Dictionary[string,bool]'), $true)) {
    throw 'Malformed rule metadata must fail closed.'
}

$features = New-Object 'System.Collections.Generic.Dictionary[string,bool]'
$features.Add('is_demo_user', $false)
$features.Add('has_custom_resolution', $false)

$windows = New-ObjectMap
$windows.Add('name', 'windows')
$windows.Add('arch', 'x86_64')

$rules = New-Object System.Collections.ArrayList
[void]$rules.Add((New-Rule 'allow' $windows $null))
$osItem = New-MetadataItem $rules
if (-not [PotatoLauncher.Services.LaunchRuleEvaluator]::IsAllowed(
    $osItem, 'windows', 'x86_64', '10.0.19045', $features, $true)) {
    throw 'A matching Windows x64 allow rule must pass.'
}
if ([PotatoLauncher.Services.LaunchRuleEvaluator]::IsAllowed(
    $osItem, 'windows', 'x86', '10.0.19045', $features, $true)) {
    throw 'A mismatched architecture must be rejected.'
}

$falseFeature = New-ObjectMap
$falseFeature.Add('has_custom_resolution', $false)
$featureRules = New-Object System.Collections.ArrayList
[void]$featureRules.Add((New-Rule 'allow' $null $falseFeature))
if (-not [PotatoLauncher.Services.LaunchRuleEvaluator]::IsAllowed(
    (New-MetadataItem $featureRules), 'windows', 'x86_64', '10.0.19045', $features, $true)) {
    throw 'A rule requiring a disabled feature must pass.'
}

$trueFeature = New-ObjectMap
$trueFeature.Add('has_custom_resolution', $true)
$trueFeatureRules = New-Object System.Collections.ArrayList
[void]$trueFeatureRules.Add((New-Rule 'allow' $null $trueFeature))
if ([PotatoLauncher.Services.LaunchRuleEvaluator]::IsAllowed(
    (New-MetadataItem $trueFeatureRules), 'windows', 'x86_64', '10.0.19045', $features, $true)) {
    throw 'A rule requiring an unavailable feature must be rejected.'
}

$orderedRules = New-Object System.Collections.ArrayList
[void]$orderedRules.Add((New-Rule 'allow' $null $null))
[void]$orderedRules.Add((New-Rule 'disallow' $windows $null))
if ([PotatoLauncher.Services.LaunchRuleEvaluator]::IsAllowed(
    (New-MetadataItem $orderedRules), 'windows', 'x86_64', '10.0.19045', $features, $true)) {
    throw 'The last matching Mojang rule must determine the result.'
}

Assert-Equal 'Simple path quoting' '"C:\Games\Minecraft"' ([PotatoLauncher.Services.ProcessArgumentEscaping]::Quote('C:\Games\Minecraft'))
Assert-Equal 'Path with spaces' '"C:\Program Files\Minecraft"' ([PotatoLauncher.Services.ProcessArgumentEscaping]::Quote('C:\Program Files\Minecraft'))
Assert-Equal 'Trailing backslash' '"C:\Game Folder\\"' ([PotatoLauncher.Services.ProcessArgumentEscaping]::Quote('C:\Game Folder\'))
Assert-Equal 'Embedded quotes' '"say \"hello\""' ([PotatoLauncher.Services.ProcessArgumentEscaping]::Quote('say "hello"'))
Assert-Equal 'Empty argument' '""' ([PotatoLauncher.Services.ProcessArgumentEscaping]::Quote(''))

Write-Host 'Launcher core tests passed: Mojang rules and Windows argument quoting.'
