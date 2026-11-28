param([string]$VisualStudio, [string]$Artifacts)
$ErrorActionPreference = 'Stop'
$webp = Join-Path $Artifacts 'libwebp'
$source = Join-Path $webp 'libwebp-1.6.0'
$build = Join-Path $webp 'build'
$release = Join-Path $build 'Release'
if (!(Test-Path (Join-Path $release 'libwebpmux.lib'))) {
    New-Item -ItemType Directory -Force -Path $webp | Out-Null
    $archive = Join-Path $webp 'libwebp-1.6.0.zip'
    if (!(Test-Path -LiteralPath $archive)) {
        curl.exe --fail --location --silent --show-error --connect-timeout 15 --max-time 90 'https://codeload.github.com/webmproject/libwebp/zip/refs/tags/v1.6.0' -o $archive
        if ($LASTEXITCODE -ne 0) { throw 'Failed to download libwebp 1.6.0.' }
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne '7A89BB7A6A0C30B5C0F521C2673635381B4E7C916585F4A1F702D3B47F15D5E5') {
        throw 'The libwebp archive checksum does not match.'
    }
    Expand-Archive -LiteralPath $archive -DestinationPath $webp -Force
    $cmake = (Get-Command cmake.exe -ErrorAction Ignore).Source
    if (!$cmake) { $cmake = Join-Path $VisualStudio 'Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe' }
    $options = @('-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded', '-DBUILD_SHARED_LIBS=OFF')
    foreach ($tool in 'ANIM_UTILS','CWEBP','DWEBP','GIF2WEBP','IMG2WEBP','VWEBP','WEBPINFO','WEBPMUX','EXTRAS') {
        $options += "-DWEBP_BUILD_$tool=OFF"
    }
    & $cmake -S $source -B $build -A x64 @options | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Failed to configure libwebp.' }
    & $cmake --build $build --config Release --target libwebpmux --parallel 6 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Failed to build libwebp.' }
}
[pscustomobject]@{
    Include = Join-Path $source 'src'
    Library = $release
    License = Join-Path $source 'COPYING'
    Patents = Join-Path $source 'PATENTS'
}
