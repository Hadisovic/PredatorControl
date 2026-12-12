param(
    [string]$Iscc = "",
    [string]$Output = "$PSScriptRoot\..\dist-release"
)
$ErrorActionPreference = 'Stop'
function Run([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed ($LASTEXITCODE)" }
}
if ([string]::IsNullOrWhiteSpace($Iscc)) {
    $candidates = @(
        (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity IDE\resources\app\node_modules\innosetup\bin\ISCC.exe')
    )
    $Iscc = $candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
    if (-not $Iscc) {
        $Iscc = (Get-ChildItem -Path 'C:\Program Files (x86)', (Join-Path $env:LOCALAPPDATA 'Programs') -Filter 'ISCC.exe' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName)
    }
    if (-not $Iscc) { throw "Could not locate ISCC.exe (Inno Setup 6)." }
}

$Output = [IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Force $Output | Out-Null
$project = [IO.Path]::GetFullPath("$PSScriptRoot\..\src\PredatorControlApp.csproj")
$build = [IO.Path]::GetFullPath("$PSScriptRoot\..\local-build\1.4.5.1")

# 1. Portable build: compressed single-file executable
$portablePublishDir = Join-Path $build 'publish-portable'
Run 'dotnet' @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true', '-o', $portablePublishDir)
$portableApp = Join-Path $portablePublishDir 'PredatorControlApp.exe'
$portableDest = Join-Path $Output 'PredatorControl-Portable-1.4.5.1.exe'
if (Test-Path -LiteralPath $portableDest) {
    $portableOld = Join-Path $Output 'PredatorControl-Portable-1.4.5.1.old.exe'
    Remove-Item -LiteralPath $portableOld -Force -ErrorAction SilentlyContinue
    Move-Item -LiteralPath $portableDest -Destination $portableOld -Force -ErrorAction SilentlyContinue
}
Copy-Item -LiteralPath $portableApp -Destination $portableDest -Force

# 2. Setup build (Option B): uncompressed single-file executable so Windows memory-maps shared pages cleanly (lower private RAM)
$setupPublishDir = Join-Path $build 'publish-setup'
Run 'dotnet' @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:UncompressedSingleFile=true', '-o', $setupPublishDir)
$setupApp = Join-Path $setupPublishDir 'PredatorControlApp.exe'

$webViewPackage = (& dotnet msbuild $project '-getProperty:PkgMicrosoft_Web_WebView2' '-nologo').Trim()
if ($LASTEXITCODE -ne 0) { throw "Could not locate the restored WebView2 SDK package ($LASTEXITCODE)" }
$loader = Join-Path $webViewPackage 'runtimes\win-x64\native\WebView2Loader.dll'
if (!(Test-Path -LiteralPath $loader -PathType Leaf)) { throw "The WebView2 loader was not found: $loader" }

$hash = (Get-FileHash -LiteralPath $setupApp).Hash.ToLowerInvariant()
$installerOutput = Join-Path ([IO.Path]::GetTempPath()) ("PredatorControl-Setup-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $installerOutput | Out-Null
try {
    Run $Iscc @("/DAppExe=$setupApp", "/DAppHash=$hash", "/DLoaderDll=$loader", "/DOutputDir=$installerOutput", "$PSScriptRoot\PredatorControl.iss")
    $setup = Join-Path $installerOutput 'PredatorControl-Setup-1.4.5.1.exe'
    $setupDest = Join-Path $Output 'PredatorControl-Setup-1.4.5.1.exe'
    if (Test-Path -LiteralPath $setupDest) {
        $setupOld = Join-Path $Output 'PredatorControl-Setup-1.4.5.1.old.exe'
        Remove-Item -LiteralPath $setupOld -Force -ErrorAction SilentlyContinue
        Move-Item -LiteralPath $setupDest -Destination $setupOld -Force -ErrorAction SilentlyContinue
    }
    Copy-Item -LiteralPath $setup -Destination $setupDest -Force
    Remove-Item -LiteralPath $setup
}
finally {
    if (!(Get-ChildItem -LiteralPath $installerOutput -Force)) { Remove-Item -LiteralPath $installerOutput }
}
@($portableDest, $setupDest) | ForEach-Object {
    $item = Get-Item -LiteralPath $_
    '{0}  {1}' -f (Get-FileHash $item.FullName).Hash.ToLowerInvariant(), $item.Name
} | Set-Content (Join-Path $Output 'checksums.txt') -Encoding ascii
Remove-Item (Join-Path $Output '*.old.exe') -Force -ErrorAction SilentlyContinue
Write-Host "Packaged artifacts in $Output"
