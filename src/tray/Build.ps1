$ErrorActionPreference = 'Stop'
$project = Split-Path (Split-Path $PSScriptRoot)
$build = Join-Path $project 'build'
$output = Join-Path $build 'PhraseTrail'
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Windows .NET Framework 4.7 or later is required.' }

$null = New-Item -ItemType Directory -Path $output -Force
$version = '18.1.0'
$hash = '59FFE65ADE67AD9D886267F877B634A450363CB81B94E19DB9CA4C36461416F6'
$package = Join-Path $build "yamldotnet.$version.nupkg"
function Read-PackageHash([string] $path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try { [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose(); $sha.Dispose() }
}
if (-not (Test-Path -LiteralPath $package)) {
    $download = "$package.$PID.download"
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/yamldotnet/$version/yamldotnet.$version.nupkg" `
            -OutFile $download -TimeoutSec 30
        if ((Read-PackageHash $download) -ne $hash) { throw 'The YamlDotNet download hash did not match.' }
        Move-Item -LiteralPath $download -Destination $package
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
}
if ((Read-PackageHash $package) -ne $hash) {
    throw "The YamlDotNet package hash did not match. Replace $package with the official $version package."
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($package)
$parser = Join-Path $output 'YamlDotNet.dll'
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('lib/net47/YamlDotNet.dll'), $parser, $true)
} finally { $archive.Dispose() }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'YamlDotNet.LICENSE.txt') -Destination $output
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName
$buildDate = (Get-Date).ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
$buildInfo = Join-Path $build "TrayBuildDate.$PID.cs"
try {
    Set-Content -LiteralPath $buildInfo -Encoding UTF8 -Value ('[assembly: System.Reflection.AssemblyMetadata("BuildDate", "{0}")]' -f $buildDate)
    & $compiler /nologo /target:winexe /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll "/r:$parser" `
        "/win32manifest:$PSScriptRoot\Tray.manifest" "/win32icon:$PSScriptRoot\PhraseTrail.ico" `
        "/resource:$PSScriptRoot\PhraseTrail.ico,PhraseTrail.ico" "/out:$output\PhraseTrail.exe" $sources $buildInfo
} finally { Remove-Item -LiteralPath $buildInfo -ErrorAction SilentlyContinue }
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
