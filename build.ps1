[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root = $PSScriptRoot
$cache = Join-Path $root '.build'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $cache, $dist | Out-Null

function Get-BuildPackage([string]$Id, [string]$Version, [string]$Sha256, [string]$Folder) {
    $name = "$Id.$Version"
    $archive = Join-Path $cache "$name.nupkg"
    if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
        $partial = Join-Path $cache ($name + '.' + [Guid]::NewGuid().ToString('N') + '.download')
        try {
            Invoke-WebRequest -UseBasicParsing -TimeoutSec 120 -Uri "https://api.nuget.org/v3-flatcontainer/$Id/$Version/$name.nupkg" -OutFile $partial
            if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $Sha256) {
                throw "Downloaded package does not match its pinned SHA-256 ($name)."
            }
            try { [IO.File]::Move($partial, $archive) }
            catch [IO.IOException] {
                if (!(Test-Path -LiteralPath $archive -PathType Leaf)) { throw }
            }
        } finally {
            if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial }
        }
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $Sha256) {
        throw "Cached package does not match its pinned SHA-256. Remove $archive and retry."
    }

    $destination = Join-Path $scratch $Folder
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $destination)
    return $destination
}

$temporaryRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
$scratch = Join-Path $temporaryRoot ('Aria2Build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
try {
    $roslyn = Get-BuildPackage 'microsoft.net.compilers.toolset' '4.14.0' '941A9CF3EA618D88D01A3DD6B1A45A06BCF07716A9F81CE4031CAA3EDD24A845' 'csc'
    $framework = Get-BuildPackage 'microsoft.netframework.referenceassemblies.net48' '1.0.3' '8A7E348538E7EB91351696911689F49E3D4F63F8BAB517432BBE159B8B1104A2' 'ref'
    $csc = Join-Path $roslyn 'tasks\net472\csc.exe'
    $refs = Join-Path $framework 'build\.NETFramework\v4.8'
    $sources = @('AriaEngine.cs', 'AssemblyInfo.cs', 'MainForm.cs', 'Program.cs', 'Updater.cs')
    $assemblies = @('mscorlib', 'System', 'System.Core', 'System.Drawing', 'System.IO.Compression',
        'System.Net.Http', 'System.Web.Extensions', 'System.Windows.Forms')
    $output = Join-Path $scratch 'Aria2-Downloader.exe'
    $options = @('/nologo', '/noconfig', '/nostdlib+', '/target:winexe', '/platform:x64', '/langversion:5',
        '/optimize+', '/deterministic+', '/debug-', '/codepage:65001', "/pathmap:$root=/_/", "/out:$output",
        "/win32manifest:$(Join-Path $root 'src\app.manifest')")
    $options += $assemblies | ForEach-Object { "/reference:$(Join-Path $refs ($_.ToString() + '.dll'))" }
    $options += $sources | ForEach-Object { Join-Path (Join-Path $root 'src') $_ }
    & $csc @options
    if ($LASTEXITCODE -ne 0) { throw "C# compiler exited with code $LASTEXITCODE." }

    $app = Join-Path $dist 'Aria2-Downloader.exe'
    [IO.File]::WriteAllBytes($app, [IO.File]::ReadAllBytes($output))
    Get-FileHash -LiteralPath $app -Algorithm SHA256
} finally {
    $resolved = (Resolve-Path -LiteralPath $scratch).Path
    if ((Split-Path -Parent $resolved) -eq $temporaryRoot.TrimEnd('\') -and (Split-Path -Leaf $resolved) -match '^Aria2Build-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
