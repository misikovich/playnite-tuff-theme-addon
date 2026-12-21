# Builds the extension and copies theme + extension into Playnite. Close Playnite first.
#   -Activate      also selects Quiet Console as the fullscreen theme
#   -ProgramDir    folder with Playnite.FullscreenApp.exe
#   -DataDir       Playnite's data folder (for a portable Playnite this is the program folder)
param([switch]$Activate, [string]$ProgramDir = "$env:LOCALAPPDATA\Playnite", [string]$DataDir = "$env:APPDATA\Playnite")
$ErrorActionPreference = 'Stop'
if (!(Test-Path "$ProgramDir\Playnite.SDK.dll")) { throw "Playnite not found in $ProgramDir. Pass -ProgramDir (and -DataDir for a portable Playnite)." }
if (!(Test-Path $DataDir)) { throw "Playnite data folder not found: $DataDir. Pass -DataDir." }
if (Get-Process Playnite.FullscreenApp, Playnite.DesktopApp -ErrorAction SilentlyContinue) { throw 'Close Playnite first.' }
& "$PSScriptRoot\QuietMotion\build.ps1" -ProgramDir $ProgramDir
if ($LASTEXITCODE) { throw 'Build failed' }
$themeId = 'QuietConsole_1f6b8c0e-52d7-4a39-9e4c-8a70c3d5b216'
$theme = "$DataDir\Themes\Fullscreen\$themeId"
$ext = "$DataDir\Extensions\QuietMotion_7d0c3a52-4b1e-4c57-9a63-51f1d2c4e8b7"
New-Item $theme, $ext -ItemType Directory -Force | Out-Null
Copy-Item "$PSScriptRoot\QuietConsole\*" $theme -Recurse -Force
Copy-Item "$PSScriptRoot\QuietMotion\bin\*" $ext -Force
'Installed theme and extension.'
if ($Activate) {
    $config = "$DataDir\fullscreenConfig.json"
    $text = if (Test-Path $config) { [IO.File]::ReadAllText($config) } else { '' }
    $pattern = [regex]'("Theme"\s*:\s*)"[^"]*"'
    if ($pattern.IsMatch($text)) {
        Copy-Item $config "$config.before-quiet-console" -Force
        [IO.File]::WriteAllText($config, $pattern.Replace($text, "`$1`"$themeId`"", 1))
        'Quiet Console is now the fullscreen theme.'
    }
    else { 'Could not set the theme. Pick Quiet Console in fullscreen mode: Menu > Settings > Visuals.' }
}
