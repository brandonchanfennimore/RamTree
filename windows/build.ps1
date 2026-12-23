# Builds windows\RAMTree.exe with the C# compiler that comes with Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$net\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /warn:4 `
    "/out:$PSScriptRoot\RAMTree.exe" "/win32icon:$PSScriptRoot\AppIcon.ico" "/lib:$net,$net\WPF" `
    /r:System.dll /r:System.Core.dll /r:System.Xaml.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll `
    "$PSScriptRoot\RAMTree.cs"
if ($LASTEXITCODE) { throw "Build failed" }
Write-Host "Built $PSScriptRoot\RAMTree.exe"
