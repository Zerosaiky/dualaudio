param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'Install .NET Framework 4.8 and run this build on Windows.'
}
$referenceRoot = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
if (-not (Test-Path -LiteralPath (Join-Path $referenceRoot 'mscorlib.dll'))) {
    $referenceRoot = $framework
}
$references = @()
foreach ($name in @('mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.Windows.Forms', 'System.Xaml', 'System.Xml', 'WindowsBase', 'PresentationCore', 'PresentationFramework')) {
    $path = Join-Path $referenceRoot ($name + '.dll')
    if (-not (Test-Path -LiteralPath $path)) {
        $path = Join-Path (Join-Path $referenceRoot 'WPF') ($name + '.dll')
    }
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Missing $name. Install .NET Framework 4.8 Developer Pack."
    }
    $references += "/reference:$path"
}
$output = Join-Path $root "out\$Configuration"
New-Item -ItemType Directory -Force -Path $output | Out-Null
$options = @('/nologo', '/noconfig', '/nostdlib+', '/target:winexe', '/platform:anycpu', '/codepage:65001', '/warn:4')
$options += "/out:$(Join-Path $output 'DualAudio.exe')"
$options += "/resource:$(Join-Path $root 'src\Main.xaml'),Main.xaml"
$options += "/win32icon:$(Join-Path $root 'src\DualAudio.ico')"
if ($Configuration -eq 'Release') {
    $options += @('/define:DISTRIBUTION', '/optimize+', '/debug-')
} else {
    $options += @('/define:DEBUG,TRACE', '/optimize-', '/debug+')
}
$sources = @('Audio.cs', 'Devices.cs', 'DualAudio.cs', 'Router.cs') | ForEach-Object { Join-Path $root "src\$_" }
& $compiler @options @references @sources
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }
Write-Output "Built $(Join-Path $output 'DualAudio.exe')"
