param(
    [string]$PluginSdkPath,
    [string]$SnipLiteRoot = (Join-Path $PSScriptRoot '..\snip-lite')
)

$ErrorActionPreference = 'Stop'
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$nativeOutput = Join-Path $artifacts 'native'
New-Item -ItemType Directory -Path $nativeOutput -Force | Out-Null

if ($PluginSdkPath) {
    $PluginSdkPath = (Resolve-Path -LiteralPath $PluginSdkPath).Path
} else {
    $sdkOutput = Join-Path $artifacts 'sdk'
    $sdkProject = Join-Path $SnipLiteRoot 'src\SnipLite.Plugin.Abstractions\SnipLite.Plugin.Abstractions.csproj'
    dotnet build $sdkProject -c Release --artifacts-path $sdkOutput -p:NuGetAudit=false --ignore-failed-sources -nologo
    if ($LASTEXITCODE -ne 0) { throw 'Failed to build the SnipLite plugin SDK.' }
    $PluginSdkPath = Join-Path $sdkOutput 'bin\SnipLite.Plugin.Abstractions\release\SnipLite.Plugin.Abstractions.dll'
}

$installation = $env:VSINSTALLDIR
$setupLine = ''
if ($env:VSCMD_ARG_TGT_ARCH -ne 'x64' -or -not (Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $vswhere = Join-Path "${env:ProgramFiles(x86)}" 'Microsoft Visual Studio\Installer\vswhere.exe'
    $installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (!$installation) { throw 'Visual Studio with the x64 C++ tools is required.' }
    $vcvars = Join-Path $installation 'VC\Auxiliary\Build\vcvars64.bat'
    $setupLine = "call ""$vcvars"" >nul"
}

$echo = & (Join-Path $PSScriptRoot 'Build-Echo.ps1') -SetupLine $setupLine -Artifacts $artifacts
$webp = & (Join-Path $PSScriptRoot 'Build-WebP.ps1') -VisualStudio $installation -Artifacts $artifacts
$source = Join-Path $PSScriptRoot 'native\RecorderNative.cpp'
$nativeDll = Join-Path $nativeOutput 'ScreenRecorder.Native.dll'
$buildCmd = Join-Path $nativeOutput 'build-native.cmd'
@"
@echo off
$setupLine
if errorlevel 1 exit /b %errorlevel%
cd /d "$nativeOutput"
cl.exe /nologo /LD /MT /O2 /std:c++20 /EHsc /W4 /utf-8 /I"$($webp.Include)" /I"$($echo.Include)" "$source" /Fe:"$nativeDll" /link d3d11.lib dxgi.lib gdi32.lib windowsapp.lib ole32.lib user32.lib mfplat.lib mfreadwrite.lib mfuuid.lib /LIBPATH:"$($webp.Library)" libwebpmux.lib libwebp.lib libsharpyuv.lib "$($echo.Library)"
"@ | Set-Content -LiteralPath $buildCmd -Encoding oem
& $buildCmd
if ($LASTEXITCODE -ne 0) { throw 'Failed to build the native screen recorder.' }

$managedOutput = Join-Path $artifacts 'managed'
$project = Join-Path $PSScriptRoot 'src\SnipLite.ScreenRecorder.csproj'
dotnet build $project -c Release --artifacts-path $managedOutput "-p:PluginSdkPath=$PluginSdkPath" "-p:RecorderNativePath=$nativeDll" -p:NuGetAudit=false --ignore-failed-sources -nologo
if ($LASTEXITCODE -ne 0) { throw 'Failed to build the screen recorder plugin.' }

$output = Join-Path $managedOutput 'bin\SnipLite.ScreenRecorder\release'
$manifest = Get-Content -LiteralPath (Join-Path $output 'plugin.json') -Raw | ConvertFrom-Json
$package = Join-Path $artifacts "$($manifest.id)-$($manifest.version)-win-x64.snipplugin"
Copy-Item -LiteralPath $echo.License -Destination (Join-Path $output 'SpeexDSP-COPYING')
Copy-Item -LiteralPath $webp.License -Destination (Join-Path $output 'libwebp-COPYING')
Copy-Item -LiteralPath $webp.Patents -Destination (Join-Path $output 'libwebp-PATENTS')
$paths = 'plugin.json', 'SnipLite.ScreenRecorder.dll', 'SnipLite.ScreenRecorder.deps.json', 'ScreenRecorder.Native.dll', 'assets/record.png', 'LICENSE', 'libwebp-COPYING', 'libwebp-PATENTS', 'SpeexDSP-COPYING'
$paths += 'KGySoft.Drawing.Core.dll', 'KGySoft.CoreLibraries.dll', 'KGySoft.Drawing.Core-LICENSE', 'KGySoft.CoreLibraries-LICENSE'
Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Create($package)
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($name in $paths) {
            $entry = $archive.CreateEntry($name)
            $entryStream = $entry.Open()
            try {
                $inputStream = [IO.File]::OpenRead((Join-Path $output $name))
                try { $inputStream.CopyTo($entryStream) }
                finally { $inputStream.Dispose() }
            }
            finally { $entryStream.Dispose() }
        }
    }
    finally { $archive.Dispose() }
}
finally { $stream.Dispose() }

Get-Item -LiteralPath $package
