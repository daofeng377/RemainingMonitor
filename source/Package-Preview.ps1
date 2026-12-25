param(
    [Parameter(Mandatory=$true)]
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$packageRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$staging = Join-Path $packageRoot 'preview-files'
New-Item -ItemType Directory -Path $staging -Force | Out-Null

$exe = & (Join-Path $PSScriptRoot 'Build.ps1') -OutputDirectory $staging -PortablePreview
if ($exe -isnot [string] -or !(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw '找不到预览版可执行文件。'
}
$guide = Join-Path $staging '先看这里.txt'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'deployment\便携预览说明.txt') -Destination $guide -Force
$license = Join-Path $staging 'LICENSE'
Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'LICENSE') -Destination $license -Force

$zip = Join-Path $packageRoot '余量监控-便携预览.zip'
Compress-Archive -LiteralPath @($exe,$guide,$license) -DestinationPath $zip -CompressionLevel Optimal -Force
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($zip+'.sha256', $hash+[Environment]::NewLine, [Text.Encoding]::ASCII)
Write-Output $zip
