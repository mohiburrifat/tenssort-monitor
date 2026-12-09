# Builds TenssortMonitor.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# No SDK or Visual Studio needed.  Run:  powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc" }

$icon = Join-Path $root 'assets\app.ico'
$logo = Join-Path $root 'assets\logo.png'
if (-not (Test-Path $icon) -or -not (Test-Path $logo)) {
    & (Join-Path $root 'tools\make-logo.ps1') -Root $root
}

$bin = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
$exe = Join-Path $bin 'TenssortMonitor.exe'
$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /platform:x64 /optimize+ /debug- "/out:$exe" "/win32icon:$icon" "/win32manifest:$(Join-Path $root 'app.manifest')" `
    "/resource:$logo,TenssortMonitor.logo.png" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll $sources
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Copy-Item (Join-Path $root 'App.config') (Join-Path $bin 'TenssortMonitor.exe.config') -Force
Write-Host "Built $exe"
