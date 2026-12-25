[CmdletBinding()]
param(
    [string]$EngineRoot,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [ValidateSet('OpenGL', 'Both')][string]$RenderBackends = 'Both'
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($EngineRoot)) {
    $EngineRoot = Split-Path $PSScriptRoot -Parent
}
$EngineRoot = [System.IO.Path]::GetFullPath($EngineRoot).TrimEnd('\', '/')
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\', '/')
$SavedValidationRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $EngineRoot 'Saved/Validation')).TrimEnd('\', '/')
$CanonicalPattern = '^' + [regex]::Escape(
    (Join-Path $EngineRoot 'Intermediate\Win64') + '\') +
    '(Debug|Development|Shipping)\\(Editor|Game)\\Generated\\RenderShaders$'
$IsSavedValidation = $OutputDirectory.StartsWith(
    $SavedValidationRoot + [System.IO.Path]::DirectorySeparatorChar,
    [System.StringComparison]::OrdinalIgnoreCase)
$IsCanonicalBuild = [regex]::IsMatch($OutputDirectory, $CanonicalPattern,
    [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
if (!$IsSavedValidation -and !$IsCanonicalBuild) {
    throw "SEOUTPUT014: Render shader output must use a canonical target path or Saved/Validation: $OutputDirectory"
}
$GlslValidator = $null
if ($RenderBackends -eq 'Both')
{
    $Sdk = $env:VULKAN_SDK
    if ([string]::IsNullOrWhiteSpace($Sdk))
    {
        throw 'VULKAN_SDK is required for RenderBackends Both; use OpenGL to build without Vulkan'
    }
    $Glslc = Join-Path $Sdk 'Bin/glslc.exe'
    $Validator = Join-Path $Sdk 'Bin/spirv-val.exe'
    $GlslValidator = Join-Path $Sdk 'Bin/glslangValidator.exe'
    if (!(Test-Path $Glslc) -or !(Test-Path $Validator) -or
        !(Test-Path $GlslValidator))
    {
        throw "Vulkan shader tools were not found under $Sdk"
    }
}
$SourceDirectory = Join-Path $EngineRoot 'Source/Engine/RenderCore/Shaders'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
function Get-ShaderEntries
{
    param(
        [string]$Directory,
        [string]$RelativePrefix,
        [string]$SymbolPrefix
    )
    if (!(Test-Path $Directory))
    {
        return @()
    }
    $Discovered = New-Object System.Collections.Generic.List[hashtable]
    $Files = Get-ChildItem -LiteralPath $Directory -File |
        Sort-Object -Property Name
    foreach ($File in $Files)
    {
        if ($File.Name.EndsWith('.vert.glsl', [System.StringComparison]::OrdinalIgnoreCase))
        {
            $Stem = $File.Name.Substring(0, $File.Name.Length - '.vert.glsl'.Length)
            $RelativeFile = if ([string]::IsNullOrEmpty($RelativePrefix))
            {
                $File.Name
            }
            else
            {
                "$RelativePrefix/$($File.Name)"
            }
            $Discovered.Add(@{
                Name = "${SymbolPrefix}${Stem}Vert"
                File = $RelativeFile
                Stage = 'vert'
            })
        }
        elseif ($File.Name.EndsWith('.frag.glsl', [System.StringComparison]::OrdinalIgnoreCase))
        {
            $Stem = $File.Name.Substring(0, $File.Name.Length - '.frag.glsl'.Length)
            $RelativeFile = if ([string]::IsNullOrEmpty($RelativePrefix))
            {
                $File.Name
            }
            else
            {
                "$RelativePrefix/$($File.Name)"
            }
            $Discovered.Add(@{
                Name = "${SymbolPrefix}${Stem}Frag"
                File = $RelativeFile
                Stage = 'frag'
            })
        }
    }
    return $Discovered.ToArray()
}

$Entries = @(Get-ShaderEntries -Directory $SourceDirectory -RelativePrefix '' -SymbolPrefix '')
if ($RenderBackends -eq 'OpenGL')
{
    $Entries = @()
}
$OpenGlDirectory = Join-Path $SourceDirectory 'OpenGL'
$OpenGlEntries = @(Get-ShaderEntries -Directory $OpenGlDirectory -RelativePrefix 'OpenGL' -SymbolPrefix 'OpenGL')
$Header = Join-Path $OutputDirectory 'SceneShaders.generated.h'
$Builder = [System.Text.StringBuilder]::new()
[void]$Builder.AppendLine('#pragma once')
[void]$Builder.AppendLine('#include <cstdint>')
foreach ($Entry in $Entries) {
    $Source = Join-Path $SourceDirectory $Entry.File
    $Spirv = Join-Path $OutputDirectory ($Entry.Name + '.spv')
    & $Glslc "-fshader-stage=$($Entry.Stage)" $Source -o $Spirv
    if ($LASTEXITCODE) { throw "glslc failed for $Source" }
    & $Validator $Spirv
    if ($LASTEXITCODE) { throw "spirv-val failed for $Spirv" }
    $Bytes = [System.IO.File]::ReadAllBytes($Spirv)
    if (($Bytes.Length % 4) -ne 0) { throw "Invalid SPIR-V byte count: $Spirv" }
    [void]$Builder.AppendLine("inline constexpr uint32_t $($Entry.Name)[] = {")
    for ($Index = 0; $Index -lt $Bytes.Length; $Index += 4) {
        $Word = [BitConverter]::ToUInt32($Bytes, $Index)
        [void]$Builder.Append(('0x{0:X8}u,' -f $Word))
        if ((($Index / 4) % 8) -eq 7) { [void]$Builder.AppendLine() }
    }
    [void]$Builder.AppendLine('};')
}
foreach ($Entry in $OpenGlEntries) {
    $Source = Join-Path $SourceDirectory $Entry.File
    if ($GlslValidator)
    {
        & $GlslValidator '-S' $Entry.Stage $Source
        if ($LASTEXITCODE)
        {
            throw "OpenGL shader validation failed for $Source"
        }
    }
    $SourceText = [System.IO.File]::ReadAllText($Source)
    [void]$Builder.AppendLine(('inline constexpr const char {0}[] = R"SHARPGLSL(' -f $Entry.Name))
    [void]$Builder.Append($SourceText)
    if (!$SourceText.EndsWith("`n")) { [void]$Builder.AppendLine() }
    [void]$Builder.AppendLine(')SHARPGLSL";')
}
$Temporary = $Header + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
[System.IO.File]::WriteAllText($Temporary, $Builder.ToString(),
    [System.Text.UTF8Encoding]::new($false))
Move-Item -Force -LiteralPath $Temporary -Destination $Header
