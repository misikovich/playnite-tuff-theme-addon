# Compiles the extension with the C# compiler that ships with Windows. No SDK needed.
param([string]$ProgramDir = "$env:LOCALAPPDATA\Playnite")
$pn = $ProgramDir
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$out = Join-Path $PSScriptRoot 'bin'; New-Item $out -ItemType Directory -Force | Out-Null
$refs = "$pn\Playnite.SDK.dll","$pn\Newtonsoft.Json.dll","$fw\WPF\PresentationFramework.dll","$fw\WPF\PresentationCore.dll","$fw\WPF\WindowsBase.dll","$fw\System.Xaml.dll","$fw\System.Net.Http.dll","$fw\System.dll","$fw\System.Core.dll"
$std = "$pn\netstandard.dll"; if (Test-Path $std) { $refs += $std }
& "$fw\csc.exe" /nologo /target:library /optimize+ /platform:anycpu /utf8output "/out:$out\QuietMotion.dll" ($refs | % { "/r:$_" }) (Get-ChildItem "$PSScriptRoot\src\*.cs" | % FullName)
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Copy-Item "$PSScriptRoot\extension.yaml" $out -Force
"built $out\QuietMotion.dll"
