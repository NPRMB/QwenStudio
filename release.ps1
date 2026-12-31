# Windows PowerShell 5.1 / PowerShell 7. Only builds artifacts.
param(
 [ValidateSet('All','Portable','Setup','Source')][string]$Target='All',
 [string]$ISCC=$env:ISCC,
 [string]$Destination=(Join-Path $PSScriptRoot '..\dist')
)
$ErrorActionPreference='Stop'
$version='4.0.0-beta2'
$displayVersion='V4.0 Beta2'
$stem="QwenStudio-$version"
$src=(Resolve-Path -LiteralPath $PSScriptRoot).Path
$work=Join-Path (Split-Path $src) ('build\release-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
$null=New-Item -ItemType Directory -Path $Destination -Force
$dist=(Resolve-Path -LiteralPath $Destination).Path
if($dist -eq $src -or $dist.StartsWith($src+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Output must be outside the source directory'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Write-StudioZip([string]$Folder,[string]$Name) {
    $zip=Join-Path $dist $Name
    $temp=$zip+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    [IO.Compression.ZipFile]::CreateFromDirectory($Folder,$temp,[IO.Compression.CompressionLevel]::Optimal,$true)
    if(Test-Path -LiteralPath $zip){[IO.File]::Replace($temp,$zip,[NullString]::Value)}else{[IO.File]::Move($temp,$zip)}
}
function New-SetupCover([string]$File) {
    Add-Type -AssemblyName System.Drawing
    $img=[Drawing.Image]::FromFile((Join-Path $src 'Scenes\snow.png'))
    $bmp=[Drawing.Bitmap]::new(492,942,[Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g=[Drawing.Graphics]::FromImage($bmp)
    $shade=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,492,942),[Drawing.Color]::FromArgb(190,7,23,43),[Drawing.Color]::FromArgb(0,7,23,43),90.0)
    $brand=[Drawing.Font]::new('Microsoft YaHei UI',49,[Drawing.FontStyle]::Bold,[Drawing.GraphicsUnit]::Pixel)
    $subtitle=[Drawing.Font]::new('Segoe UI',21,[Drawing.FontStyle]::Bold,[Drawing.GraphicsUnit]::Pixel)
    $mint=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(132,237,207))
    # The single 192px PNG frame in our ICO needs explicit decoding on .NET Framework 4.8.
    $raw=[IO.File]::ReadAllBytes((Join-Path $src 'QwenDesk.ico'))
    $offset=[BitConverter]::ToInt32($raw,18)
    $length=[BitConverter]::ToInt32($raw,14)
    $frame=[IO.MemoryStream]::new($raw,$offset,$length,$false)
    $icon=[Drawing.Image]::FromStream($frame)
    try{
        $g.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.TextRenderingHint=[Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $width=[int]($img.Height*492/942)
        $g.DrawImage($img,[Drawing.Rectangle]::new(0,0,492,942),[Drawing.Rectangle]::new([int](($img.Width-$width)/2),0,$width,$img.Height),[Drawing.GraphicsUnit]::Pixel)
        $g.FillRectangle($shade,0,0,492,942)
        $g.DrawImage($icon,[Drawing.Rectangle]::new(38,46,72,72))
        $g.DrawString("千问画室",$brand,[Drawing.Brushes]::White,32,136)
        $g.DrawString("QWEN STUDIO   /   $displayVersion",$subtitle,$mint,38,211)
        $g.FillRectangle($mint,40,266,88,5)
        $bmp.Save($File,[Drawing.Imaging.ImageFormat]::Bmp)
    }finally{foreach($obj in @($icon,$frame,$brand,$subtitle,$mint,$shade,$g,$bmp,$img)){$obj.Dispose()}}
}
if($Target -ne 'Source'){
    $payload=Join-Path $work "$stem-Windows-x64"
    & "$src\build.ps1" -Destination $payload
    if($Target -in 'All','Portable'){Write-StudioZip $payload "$stem-Windows-x64.zip"}
    if($Target -in 'All','Setup'){
        if(!$ISCC){
            $ISCC=@((Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6\ISCC.exe'),"$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
                Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
            if(!$ISCC){$ISCC=(Get-Command ISCC.exe -ErrorAction Stop).Source}
        }
        $helper=Join-Path $work 'support'
        & "$src\build.ps1" -Destination $helper -SetupHelper
        New-SetupCover (Join-Path $helper 'cover.bmp')
        & $ISCC '/Q' "/DPayload=$payload" "/DSupport=$helper" "/O$dist" "$src\installer\QwenStudio.iss"
        if($LASTEXITCODE -ne 0){throw 'Inno Setup compilation failed'}
    }
}
if($Target -in 'All','Source'){
    # Do not export runtime settings, build outputs or the maintainer's local paths.
    $stage=New-Item -ItemType Directory -Path (Join-Path $work 'src') -Force
    $files=@(Get-ChildItem -LiteralPath $src -File |Where-Object {$_.Extension -in '.cs','.md','.ps1','.xaml','.txt','.ico' -or $_.Name -in 'workflow.json','workflow-ui.json'})
    foreach($dot in '.gitignore','.gitattributes'){
        $dotPath=Join-Path $src $dot
        if(Test-Path -LiteralPath $dotPath){$files+=@(Get-Item -LiteralPath $dotPath -Force)}
    }
    $files=@($files|Sort-Object FullName -Unique)
    foreach($filter in 'DirectorPresets\*.txt','DirectorAssets\*.json','Support\wechat.png','Support\alipay.png','Support\links.json','installer\*.cs','installer\*.txt','installer\*.isl','installer\*.iss','installer\*.md','Scenes\*.png','docs\*.png','docs\*.svg','docs\*.gif','docs\*.md','docs\*.jpg','tools\7zr.exe','tools\wheels\*.whl','tests\*.cs','.github\workflows\*.yml','.github\ISSUE_TEMPLATE\*.yml'){
        $files+=@(Get-ChildItem -Path (Join-Path $src $filter) -File -ErrorAction SilentlyContinue)
    }
    foreach($f in $files){
        $to=Join-Path $stage.FullName $f.FullName.Substring($src.Length+1)
        $null=New-Item -ItemType Directory -Path (Split-Path $to) -Force
        Copy-Item -LiteralPath $f.FullName -Destination $to
    }
    Write-StudioZip $stage.FullName "$stem-Source.zip"
}
$lines=foreach($name in "$stem-Setup.exe","$stem-Windows-x64.zip","$stem-Source.zip"){
    $file=Join-Path $dist $name
    if(Test-Path -LiteralPath $file){"$((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant())  $name"}
}
$lines | Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Encoding ASCII
"Release files: $dist"
