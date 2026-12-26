param(
    [ValidateSet('Debug', 'Development', 'Shipping')][string]$Configuration='Debug',
    [ValidateSet('Editor', 'Game')][string]$Target='Editor')
$ErrorActionPreference='Stop'
$engineRoot=Split-Path $PSScriptRoot -Parent
$cmakeConfiguration=switch ($Configuration) { 'Debug' {'Debug'} 'Development' {'RelWithDebInfo'} 'Shipping' {'Release'} }
$buildDirectory=Join-Path $engineRoot "Intermediate/Win64/$Configuration/$Target/External/UI"
$buildRmlUi=if ($Target -eq 'Game') { 'OFF' } else { 'ON' }
if ($Target -eq 'Game')
{
    $staleRmlDirectory=Join-Path $buildDirectory 'RmlUi'
    if (Test-Path $staleRmlDirectory)
    {
        Remove-Item -Recurse -Force $staleRmlDirectory
    }
    $staleLibDirectory=Join-Path $buildDirectory $cmakeConfiguration
    if (Test-Path $staleLibDirectory)
    {
        Get-ChildItem -LiteralPath $staleLibDirectory -Filter 'rmlui*' -File | Remove-Item -Force
    }
}
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$visualStudio=& $vswhere -latest -prerelease -property installationPath
$cmake=Join-Path $visualStudio 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
if (!(Test-Path $cmake)) { $cmake=(Get-Command cmake -ErrorAction Stop).Source }
& $cmake -S "$engineRoot/External/UiBuild" -B $buildDirectory -G 'Visual Studio 18 2026' -A x64 "-DSHARPENGINE_BUILD_RMLUI=$buildRmlUi"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $cmake --build $buildDirectory --config $cmakeConfiguration --parallel 8
exit $LASTEXITCODE
