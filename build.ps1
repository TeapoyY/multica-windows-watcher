#requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2.0
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $env:DOTNET_NOLOGO='1'
    $release='MulticaWindowsWatcher-win-x64'
    if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne 'X64') {
        throw 'This release build targets Windows x64.'
    }
    $artifacts=Join-Path $PSScriptRoot 'artifacts'
    $stage=Join-Path $artifacts ('stage-'+[Guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $stage -Force
    dotnet build tests -c Release -v quiet
    if ($LASTEXITCODE -ne 0) {throw 'Test build failed'}
    dotnet .\tests\bin\Release\net10.0-windows\Tests.dll
    if ($LASTEXITCODE -ne 0) {throw 'Tests failed'}
    & .\tests\HostPolicy.Tests.ps1
    foreach ($part in 'Cli','Desktop') {
        $sub=if($part -eq 'Cli'){'cli'}else{'ui'}
        dotnet publish "src\$part" -c Release --self-contained false -o (Join-Path $stage $sub) -v quiet
        if ($LASTEXITCODE -ne 0) {throw 'Publish failed'}
    }
    foreach($file in @('LICENSE','README.md','README.zh-CN.md','package\Install.ps1','package\Uninstall.ps1','package\Paths.ps1')){
        Copy-Item -LiteralPath $file -Destination $stage
    }
    $docDir=Join-Path $stage 'docs'
    $null=New-Item -ItemType Directory -Path $docDir
    foreach ($file in 'demo.png','operations.md','settings.example.json') {
        Copy-Item -LiteralPath (Join-Path 'docs' $file) -Destination $docDir
    }
    $zip=Join-Path $artifacts ($release+'.zip')
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
    $sum=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText(($zip+'.sha256'),"$sum  $release.zip"+[Environment]::NewLine,[Text.Encoding]::ASCII)
    Write-Output "Package: $zip"
    Write-Output "Stage: $stage"
} finally {Pop-Location}
