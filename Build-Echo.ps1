param([string]$SetupLine, [string]$Artifacts)
$ErrorActionPreference = 'Stop'
$cache = Join-Path $Artifacts 'speexdsp'
New-Item -ItemType Directory -Force -Path $cache | Out-Null
$archive = Join-Path $cache 'SpeexDSP-1.2.1.zip'
if (!(Test-Path -LiteralPath $archive)) {
    curl.exe --fail --location --silent --show-error --connect-timeout 15 --max-time 90 'https://codeload.github.com/xiph/speexdsp/zip/refs/tags/SpeexDSP-1.2.1' -o $archive
    if ($LASTEXITCODE -ne 0) { throw 'Failed to download SpeexDSP.' }
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne 'BE16E16BCBC26875916A8EEDD3B5B46CB93BEF4714C49895A28F8C86B81437CF') {
    throw 'The SpeexDSP archive checksum does not match.'
}
$source = Join-Path $cache 'speexdsp-SpeexDSP-1.2.1'
$library = Join-Path $cache 'echo-1.2.1.lib'
if (!(Test-Path -LiteralPath $library)) {
    Expand-Archive -LiteralPath $archive -DestinationPath $cache -Force
    $build = Join-Path $cache 'build-echo.cmd'
    @"
@echo off
$SetupLine
if errorlevel 1 exit /b 1
cd /d "$cache"
cl.exe /nologo /c /TC /MT /O2 /W2 /D_CRT_SECURE_NO_WARNINGS /D_USE_MATH_DEFINES /DFLOATING_POINT /DUSE_SMALLFT /DEXPORT= /I"$source\include" "$source\libspeexdsp\mdf.c" "$source\libspeexdsp\fftwrap.c" "$source\libspeexdsp\smallft.c"
if errorlevel 1 exit /b 1
lib.exe /nologo /OUT:"$library" mdf.obj fftwrap.obj smallft.obj
"@ | Set-Content -LiteralPath $build -Encoding oem
    & $build | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Failed to compile SpeexDSP echo canceller.' }
}
[pscustomobject]@{
    Include = Join-Path $source 'include'
    Library = $library
    License = Join-Path $source 'COPYING'
}
