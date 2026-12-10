param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('linux-x64', 'win-x64')]
    [string]$Runtime
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$publishRoot = Join-Path $repoRoot 'artifacts/publish'
$staging = Join-Path $publishRoot ('.staging/' + $Runtime + '-' + [Guid]::NewGuid().ToString('N'))
$output = Join-Path $publishRoot $Runtime
$frontend = Join-Path $repoRoot 'src/frontend'
$backend = Join-Path $repoRoot 'src/backend/Dorbit.Monitoring.csproj'
New-Item -ItemType Directory -Force -Path $staging | Out-Null

function Invoke-Checked([scriptblock]$Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
}

Write-Host 'Publishing compact framework-dependent backend...'
Invoke-Checked { dotnet publish $backend -c Release -r $Runtime -p:PublishProfile=Compact -o $staging }
Push-Location $frontend
try {
    Write-Host 'Building frontend independently...'
    Invoke-Checked { npm ci --no-audit --no-fund }
    Invoke-Checked { npm run build }
} finally { Pop-Location }

$webRoot = Join-Path $staging 'wwwroot'
New-Item -ItemType Directory -Force -Path $webRoot | Out-Null
Get-ChildItem -LiteralPath (Join-Path $frontend 'dist') -Force | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $webRoot -Recurse -Force
}
if (-not (Test-Path -LiteralPath (Join-Path $webRoot 'index.html'))) { throw 'Frontend output is missing.' }
if (Get-ChildItem -LiteralPath $staging -Filter '*.dll') { throw 'Compact output unexpectedly contains loose DLLs.' }
foreach ($publishPath in @((Resolve-Path -LiteralPath $staging).Path, [IO.Path]::GetFullPath($output))) {
    if (-not $publishPath.StartsWith([IO.Path]::GetFullPath($publishRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Publish move target is outside the intended output directory.'
    }
}

# Keep previous output intact as a backup; stale DLLs cannot leak into the new compact output.
$backup = $null
if (Test-Path -LiteralPath $output) {
    $backup = Join-Path $publishRoot ('.backups/' + $Runtime + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N'))
    $actualOutput = (Resolve-Path -LiteralPath $output).Path
    if ($actualOutput -ne [IO.Path]::GetFullPath($output) -or
        -not $actualOutput.StartsWith([IO.Path]::GetFullPath($publishRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.Path]::GetFullPath($backup).StartsWith([IO.Path]::GetFullPath($publishRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Publish paths are outside the intended output directory.'
    }
    New-Item -ItemType Directory -Force -Path (Split-Path $backup) | Out-Null
    Move-Item -LiteralPath $actualOutput -Destination $backup
}
try { Move-Item -LiteralPath $staging -Destination $output }
catch {
    if ($backup -and -not (Test-Path -LiteralPath $output)) { Move-Item -LiteralPath $backup -Destination $output }
    throw
}
Write-Host "Published: $output"
Write-Host 'Server requires ASP.NET Core Runtime 10. Run the Dorbit.Monitoring executable from this directory.'
if ($backup) { Write-Host "Previous output preserved: $backup" }

if ($env:OS -eq 'Windows_NT') {
    try {
        Start-Process -FilePath 'explorer.exe' -ArgumentList ('"{0}"' -f $output) -ErrorAction Stop
    } catch {
        Write-Warning "Publish succeeded, but File Explorer could not be opened: $($_.Exception.Message)"
    }
}
