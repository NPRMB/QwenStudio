param([string]$Destination = "out", [switch]$Test, [switch]$SetupHelper)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
$f = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$tools = ".\tools\7zr.exe"
if ((Get-FileHash -LiteralPath $tools -Algorithm SHA256).Hash -ne 'E80DB2DAD715A6C5ADABE292D31ED54E11F4E9B99CA349827B50573B175891BC') { throw "Check 7zr.exe" }
foreach($entry in @(Get-ChildItem -Path '.\*.ps1','.\*.cs','.\installer\*.cs','.\installer\*.iss','.\installer\*.isl','.\tests\*.cs' -File)){
    $raw=[IO.File]::ReadAllBytes($entry.FullName)
    $nonAscii=$false; foreach($b in $raw){if($b -gt 127){$nonAscii=$true;break}}
    if($nonAscii -and ($raw.Length -lt 3 -or $raw[0] -ne 0xEF -or $raw[1] -ne 0xBB -or $raw[2] -ne 0xBF)){
        throw "UTF-8 BOM required for non-ASCII source: $($entry.FullName.Substring($PSScriptRoot.Length+1))"
    }
}
$manifestPath = (Resolve-Path -LiteralPath '.\DirectorAssets\preset_manifest.json').Path
$assetsPath = (Resolve-Path -LiteralPath '.\DirectorAssets\assets-qwen4.json').Path
if (!(Test-Path -LiteralPath '.\Director.xaml')) { throw 'Missing required UI resource: Director.xaml' }
$manifest = [IO.File]::ReadAllText($manifestPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
$presetProps = @($manifest.PSObject.Properties)
if ($presetProps.Count -ne 11) { throw "Expected 11 Director presets in preset_manifest.json, found $($presetProps.Count)" }
$expectedPresetNames = @{}
$presetResources = @()
foreach ($prop in $presetProps) {
    $fileName = [string]$prop.Name
    $expectedHash = ([string]$prop.Value).ToLowerInvariant()
    if ($fileName -notmatch '^(\d{2})_') { throw "Invalid preset file name in manifest: $fileName" }
    $nn = $Matches[1]
    $presetRel = Join-Path 'DirectorPresets' $fileName
    if (!(Test-Path -LiteralPath $presetRel)) { throw "Missing Director preset file: $presetRel" }
    $presetFull = (Resolve-Path -LiteralPath $presetRel).Path
    $raw = [IO.File]::ReadAllBytes($presetFull)
    if ($raw.Length -ge 3 -and $raw[0] -eq 0xEF -and $raw[1] -eq 0xBB -and $raw[2] -eq 0xBF) {
        throw "Director preset must NOT contain UTF-8 BOM: $presetRel"
    }
    $actualHash = (Get-FileHash -LiteralPath $presetFull -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualHash -ne $expectedHash) {
        throw "Director preset SHA-256 mismatch for $presetRel (expected $expectedHash, got $actualHash)"
    }
    $expectedPresetNames[$fileName] = $true
    $presetResources += "/resource:$presetRel,DirectorPresets.$nn.txt"
}
foreach ($diskPreset in @(Get-ChildItem -LiteralPath '.\DirectorPresets' -Filter '*.txt' -File)) {
    if (!$expectedPresetNames.ContainsKey($diskPreset.Name)) {
        throw "Unexpected extra file in DirectorPresets: $($diskPreset.Name)"
    }
}
if (!(Test-Path -LiteralPath $Destination)){New-Item -Path $Destination -ItemType Directory | Out-Null}
$target = (Resolve-Path -LiteralPath $Destination).Path
if($target -eq $PSScriptRoot){throw "Specify a separate output directory."}
$src = @(Get-ChildItem -Filter '*.cs' -File | Sort-Object Name | Select-Object -ExpandProperty FullName)
$main = 'Program'
$kind = 'winexe'
if($SetupHelper) {
    if($Test){throw 'Choose one build target.'}
    $src += (Resolve-Path -LiteralPath '.\installer\SetupSupport.cs').Path
    $main='SetupSupport'
}
if($Test) {
    $src += @(Get-ChildItem -LiteralPath '.\tests' -Filter '*.cs' -File | Sort-Object Name | Select-Object -ExpandProperty FullName)
    $main='Smoke'
    $kind='exe'
}
$binary=if($SetupHelper){'SetupSupport.exe'}else{'QwenDesk.exe'}
& "$f\csc.exe" /nologo "/target:$kind" "/main:$main" /win32icon:QwenDesk.ico /platform:x64 /optimize+ /codepage:65001 /r:Microsoft.CSharp.dll /r:Microsoft.VisualBasic.dll /r:System.Management.dll /r:System.Security.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Xaml.dll "/r:$f\WPF\WindowsBase.dll" "/r:$f\WPF\PresentationCore.dll" "/r:$f\WPF\PresentationFramework.dll" /resource:DirectorAssets\runtime-b13810.json,DirectorAssets.runtime-b13810.json /resource:panel.xaml /resource:Director.xaml,Director.xaml /resource:Wizard.xaml /resource:Notice.xaml /resource:Support.xaml /resource:Support\wechat.png,Support.wechat.png /resource:Support\alipay.png,Support.alipay.png /resource:Support\links.json,Support.links.json /resource:workflow.json /resource:workflow-ui.json,workflow-ui.json /resource:DirectorAssets\preset_manifest.json,DirectorAssets.preset_manifest.json /resource:DirectorAssets\assets-qwen4.json,DirectorAssets.assets-qwen4.json @presetResources "/out:$target\$binary" @src
if($LASTEXITCODE -ne 0){throw 'C# compiler failed'}
if($SetupHelper){Write-Output "Built $target\$binary";return}
foreach($file in 'QwenDesk.ico','README.txt','NOTICE.txt','LICENSE.txt') {
    if(Test-Path -LiteralPath $file){Copy-Item -LiteralPath $file -Destination $target -Force}
}
foreach($folder in 'Scenes','tools'){
    $out = Join-Path $target $folder
    if(!(Test-Path -LiteralPath $out)){New-Item -Path $out -ItemType Directory|Out-Null}
    if ($folder -eq 'tools') { Copy-Item -LiteralPath $tools -Destination $out -Force }
    else {Get-ChildItem -LiteralPath '.\Scenes' -File -Filter '*.png'|Copy-Item -Destination $out -Force}
}
Copy-Item -LiteralPath ".\tools\wheels" -Destination (Join-Path $target "tools") -Recurse -Force
"Built $target\QwenDesk.exe"
} finally { Pop-Location }
