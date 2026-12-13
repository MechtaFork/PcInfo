# Сборка «Сведений о ПК»: один exe (self-contained, win-x64), portable zip и установщик Inno Setup.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\build.ps1
# Результат - в dist\ (не в git). Ничего не устанавливает и не выпускает.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$version = ([xml](Get-Content (Join-Path $root 'src\PcInfo.App\PcInfo.App.csproj') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
New-Item -ItemType Directory -Force $dist | Out-Null
$pub = Join-Path $root 'src\PcInfo.App\bin\publish'
& dotnet publish (Join-Path $root 'src\PcInfo.App') -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -m:2 -o $pub
if ($LASTEXITCODE -ne 0) { throw "dotnet publish: $LASTEXITCODE" }
Copy-Item (Join-Path $pub 'PcInfo.exe') (Join-Path $dist 'PcInfo.exe') -Force
$zip = Join-Path $dist "PcInfo-$version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $dist 'PcInfo.exe') -DestinationPath $zip
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'нет Inno Setup 6 (ISCC.exe)' }
& $iscc /Q (Join-Path $root 'installer\PcInfo.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC: $LASTEXITCODE" }
Get-ChildItem $dist | Format-Table Name, Length
