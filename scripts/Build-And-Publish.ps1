$ErrorActionPreference = "Stop"

# 1. Stop any running instance of TNLauncher
Get-Process -Name "TNLauncher" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

$workspaceDir = "C:\Antigravity\TNLaunch"
$namedDevDir  = "C:\Antigravity\TNLauncher"
$publishDir   = "C:\App\TNLauncher"

# 2. Ensure target directories exist
if (!(Test-Path $publishDir)) {
    New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
}
if (!(Test-Path $namedDevDir)) {
    New-Item -ItemType Directory -Path $namedDevDir -Force | Out-Null
}

# 3. Sync source files to C:\Antigravity\TNLauncher so both folders are strictly identical
foreach ($sub in @("Assets", "Models", "Services", "scripts")) {
    $srcSub = Join-Path $workspaceDir $sub
    $dstSub = Join-Path $namedDevDir $sub
    if (Test-Path $srcSub) {
        if (!(Test-Path $dstSub)) {
            New-Item -ItemType Directory -Path $dstSub -Force | Out-Null
        }
        try { Copy-Item -Path "$srcSub\*" -Destination $dstSub -Recurse -Force } catch { Write-Warning "Copie miroir ignoree : $($_.Exception.Message)" }
    }
}
foreach ($file in @("TNLauncher.csproj", "App.xaml", "App.xaml.cs", "MainWindow.xaml", "MainWindow.xaml.cs")) {
    $srcFile = Join-Path $workspaceDir $file
    if (Test-Path $srcFile) {
        try { Copy-Item -Path $srcFile -Destination (Join-Path $namedDevDir $file) -Force } catch { Write-Warning "Copie miroir ignoree : $($_.Exception.Message)" }
    }
}

# 4. Build and Publish Release executable into C:\App\TNLauncher
Set-Location $workspaceDir
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o $publishDir

# Copy Assets to publish folder as well
$pubAssets = Join-Path $publishDir "Assets"
if (!(Test-Path $pubAssets)) {
    New-Item -ItemType Directory -Path $pubAssets -Force | Out-Null
}
Copy-Item -Path "$workspaceDir\Assets\*" -Destination $pubAssets -Force

Write-Host "Published successfully to C:\App\TNLauncher\TNLauncher.exe"

# 4b. Release ZIP + SHA-256 fingerprint (artifacts\ is git-ignored)
[xml]$csproj = Get-Content (Join-Path $workspaceDir "TNLauncher.csproj")
$version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { $version = "0.0.0" }
$artifactsDir = Join-Path $workspaceDir "artifacts"
if (!(Test-Path $artifactsDir)) {
    New-Item -ItemType Directory -Path $artifactsDir -Force | Out-Null
}
$zipName = "TNLauncher-v$version-win-x64.zip"
$zipPath = Join-Path $artifactsDir $zipName
$staging = Join-Path $artifactsDir "staging"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
$stagingApp = Join-Path $staging "TNLauncher"
New-Item -ItemType Directory -Path $stagingApp -Force | Out-Null
Copy-Item -Path (Join-Path $publishDir "TNLauncher.exe") -Destination $stagingApp -Force
Copy-Item -Path $pubAssets -Destination $stagingApp -Recurse -Force
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path "$staging\*" -DestinationPath $zipPath
Remove-Item $staging -Recurse -Force
$hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$zipPath.sha256" -Value "$hash  $zipName" -Encoding ascii
Write-Host "Release ZIP : $zipPath"
Write-Host "SHA-256     : $hash"

# 5. Relaunch TNLauncher on the user's interactive Winsta0\Default desktop via Scheduled Task (/IT)
$exePath = "C:\App\TNLauncher\TNLauncher.exe"
$taskName = "TNLauncher_Interactive_Start"
schtasks /Create /TN $taskName /TR "`"$exePath`"" /SC ONCE /ST 00:00 /IT /F | Out-Null
schtasks /Run /TN $taskName | Out-Null
Start-Sleep -Milliseconds 1200
schtasks /Delete /TN $taskName /F | Out-Null
Write-Host "Launched TNLauncher interactively on Winsta0\Default desktop."
