param([string]$Destination = "out", [switch]$Test, [switch]$SetupHelper)
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
$f = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$tools = ".\tools\7zr.exe"
if ((Get-FileHash -LiteralPath $tools -Algorithm SHA256).Hash -ne 'E80DB2DAD715A6C5ADABE292D31ED54E11F4E9B99CA349827B50573B175891BC') { throw "Check 7zr.exe" }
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
& "$f\csc.exe" /nologo "/target:$kind" "/main:$main" /win32icon:QwenDesk.ico /platform:x64 /optimize+ /codepage:65001 /r:Microsoft.CSharp.dll /r:Microsoft.VisualBasic.dll /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Xaml.dll "/r:$f\WPF\WindowsBase.dll" "/r:$f\WPF\PresentationCore.dll" "/r:$f\WPF\PresentationFramework.dll" /resource:panel.xaml /resource:Wizard.xaml /resource:Notice.xaml /resource:Support.xaml /resource:Support\wechat.png,Support.wechat.png /resource:Support\alipay.png,Support.alipay.png /resource:Support\links.json,Support.links.json /resource:workflow.json /resource:workflow-ui.json,workflow-ui.json "/out:$target\$binary" @src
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
