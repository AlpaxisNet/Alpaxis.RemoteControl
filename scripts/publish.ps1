# Builds the packages users download, on Windows: one program file per system, with everything it needs inside, and a copy named with the version.
#
#   powershell -File scripts/publish.ps1 [win-x64] [linux-x64] ...      (default: win-x64)
#
# The same as scripts/publish.sh. Output: bin/<system>/ and publish/RemoteControl-<version>-<system>[.exe].
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Systems)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
if (-not $Systems -or $Systems.Count -eq 0) { $Systems = @('win-x64') }
$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
foreach ($system in $Systems) {
    $out = Join-Path 'publish' $system
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    dotnet publish src/RemoteControl.App/RemoteControl.App.csproj -c Release -r $system --self-contained true `
        -p:DebugType=embedded -o $out --nologo -v:quiet
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $system" }
    New-Item -ItemType Directory -Force (Join-Path 'bin' $system) | Out-Null
    Copy-Item -Force (Join-Path $out 'RemoteControl*') (Join-Path 'bin' $system)
    $extension = if ($system -like 'win-*') { '.exe' } else { '' }
    Copy-Item -Force (Join-Path $out "RemoteControl$extension") (Join-Path 'publish' "RemoteControl-$version-$system$extension")
    Write-Host "$system`: bin/$system and publish/RemoteControl-$version-$system$extension"
}
