param([string]$Output=(Join-Path $PSScriptRoot 'VideoMerge.exe'))
$ErrorActionPreference='Stop'
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (!(Test-Path "$framework\csc.exe")) { $framework = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
Push-Location $PSScriptRoot
try {
    $opts=@('/nologo','/target:winexe','/optimize+','/platform:anycpu','/codepage:65001',
      "/out:$Output","/r:$framework\WPF\WindowsBase.dll","/r:$framework\WPF\PresentationCore.dll",
      "/r:$framework\WPF\PresentationFramework.dll","/r:$framework\System.Xaml.dll",
      '/resource:Main.xaml,Main.xaml','/resource:Card.xaml,Card.xaml','/resource:App.ico,App.ico',
      '/win32icon:App.ico','App.cs','Media.cs')
    & "$framework\csc.exe" @opts
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
} finally { Pop-Location }
