param([switch]$Test, [switch]$Stage)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $net = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $metadata = Join-Path $env:WINDIR 'System32\WinMetadata'
    $refs = @('System.Runtime','System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime',
        'System.Threading.Tasks','System.Collections','System.Net.Http','System.Security','System.Drawing',
        'System.Web.Extensions','System.Windows.Forms','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework','System.Xaml')
    $flags = @('/nologo','/utf8output','/codepage:65001','/langversion:5','/platform:x64','/optimize+','/warn:4')
    foreach ($ref in $refs) { $flags += "/r:$net\$ref.dll" }
    foreach ($ref in @('Foundation','Media','Graphics','Globalization','Storage','System')) {
        $flags += "/r:$metadata\Windows.$ref.winmd"
    }
    foreach ($item in Get-ChildItem 'src' -Filter '*.xaml') {
        $flags += "/resource:$($item.FullName),$($item.Name)"
    }
    foreach ($item in @('russian_trusted_root_ca_pem.crt','russian_trusted_sub_ca_pem.crt')) {
        $flags += "/resource:src\$item,$item"
    }
    if (Test-Path 'src\app.manifest') { $flags += '/win32manifest:src\app.manifest' }
    $flags += '/win32icon:src\Focus.ico'
    $flags += '/resource:src\Focus.ico,Focus.ico'
    $flags += '/resource:Guide.html,Guide.html'
    $sources = @((Get-ChildItem 'src' -Filter '*.cs').FullName)
    if ($Test) {
        $checks = @((Get-ChildItem 'tests' -Filter '*.cs').FullName)
        & "$net\csc.exe" @flags /target:exe /main:Focus.Tests /out:tests\Checks.exe @sources @checks
        if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
        & '.\tests\Checks.exe'
        if ($LASTEXITCODE -ne 0) { throw 'Checks failed' }
    } else {
        $output = if ($Stage) { 'Focus.next.exe' } else { 'Focus.exe' }
        & "$net\csc.exe" @flags /target:winexe "/out:$output" @sources
        if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
        Get-Item -LiteralPath $output | Select-Object FullName,Length,LastWriteTime
    }
} finally {
    Pop-Location
}

