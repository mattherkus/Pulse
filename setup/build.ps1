param([string]$Compiler = 'ISCC.exe')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    dotnet publish src\Pulse.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:UseSharedCompilation=false --disable-build-servers -o out
    if ($LASTEXITCODE -ne 0) { throw 'Failed to publish Pulse.exe' }
    & $Compiler setup\Pulse.iss
    if ($LASTEXITCODE -ne 0) { throw 'Failed to compile installer' }
    $checksums = foreach ($name in 'Pulse-Setup.exe','Pulse.exe') {
        $hash = (Get-FileHash -LiteralPath (Join-Path 'out' $name) -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $name"
    }
    $checksums | Set-Content -LiteralPath out\SHA256SUMS.txt -Encoding ascii
    $checksums
} finally {
    Pop-Location
}
