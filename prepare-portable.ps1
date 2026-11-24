[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot 'artifacts/portable'),
    [string]$ModelPath
)

$ErrorActionPreference = 'Stop'

function Assert-EmptyOutputDirectory {
    param([string]$Path)

    if (Test-Path -LiteralPath $Path) {
        if (!(Test-Path -LiteralPath $Path -PathType Container) -or
            (Get-ChildItem -LiteralPath $Path -Force | Select-Object -First 1)) {
            throw "Output directory must be new or empty: $Path"
        }
    }
}

function Invoke-Checked {
    param([string]$Command, [string[]]$Arguments)

    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
Assert-EmptyOutputDirectory $outputPath

$frontendRoot = Join-Path $PSScriptRoot 'src/ReactFrontend'
$frontendApp = Join-Path $frontendRoot 'react-frontend'
$project = Join-Path $PSScriptRoot 'src/CsharpBackend/CsharpBackend/CsharpBackend.csproj'
$metadataSource = Join-Path $PSScriptRoot 'src/metadata'

Invoke-Checked 'npm.cmd' @('--prefix', $frontendRoot, 'ci', '--include=dev')
Invoke-Checked 'npm.cmd' @('--prefix', $frontendApp, 'ci', '--include=dev')
Invoke-Checked 'npm.cmd' @('--prefix', $frontendApp, 'run', 'build')

Assert-EmptyOutputDirectory $outputPath
Invoke-Checked 'dotnet.exe' @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $outputPath)

Copy-Item -LiteralPath (Join-Path $frontendApp 'dist') -Destination (Join-Path $outputPath 'frontend') -Recurse
$metadataDir = Join-Path $outputPath 'metadata'
[void][IO.Directory]::CreateDirectory($metadataDir)
foreach ($file in 'porosty_info.json', 'rgb_colors.json') {
    Copy-Item -LiteralPath (Join-Path $metadataSource $file) -Destination $metadataDir
}

# Windows stores a sibling-relative fallback. The temporary absolute target
# never exists, so the shortcut resolves to the executable next to it.
$linkDir = Join-Path ([IO.Path]::GetTempPath()) ("DeepCore-" + [Guid]::NewGuid())
[void][IO.Directory]::CreateDirectory($linkDir)
try {
    $linkPath = Join-Path $linkDir '00 - Start DeepCore.lnk'
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($linkPath)
    $shortcut.TargetPath = Join-Path $linkDir 'CsharpBackend.exe'
    $shortcut.Save()
    Move-Item -LiteralPath $linkPath -Destination $outputPath
} finally {
    Remove-Item -LiteralPath $linkDir -Recurse -Force
}

if (!$ModelPath -or !(Test-Path -LiteralPath $ModelPath -PathType Leaf)) {
    Write-Error -ErrorAction Continue "Prepared $outputPath without models/model.onnx. The application is not ready to run; supply the backend ONNX model with -ModelPath."
    exit 1
}

$modelDir = Join-Path $outputPath 'models'
[void][IO.Directory]::CreateDirectory($modelDir)
Copy-Item -LiteralPath $ModelPath -Destination (Join-Path $modelDir 'model.onnx')
Write-Host "Portable directory prepared: $outputPath"
