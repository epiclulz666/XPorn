# Builds dist\XPorn.exe. Compiles in a short temp folder because VLC's file paths are long.
$ErrorActionPreference = 'Stop'
$work = Join-Path $env:TEMP 'reel-build'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work | Out-Null
Copy-Item "$PSScriptRoot\*.cs", "$PSScriptRoot\*.xaml", "$PSScriptRoot\*.csproj", "$PSScriptRoot\*.ico", "$PSScriptRoot\*.jpg" $work
Copy-Item "$PSScriptRoot\Themes" $work -Recurse
& "$env:ProgramFiles\dotnet\dotnet.exe" publish "$work\Reel.csproj" -c Release -o "$work\out" -nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
New-Item -ItemType Directory -Force "$PSScriptRoot\dist" | Out-Null
Copy-Item "$work\out\XPorn.exe" "$PSScriptRoot\dist\XPorn.exe" -Force
