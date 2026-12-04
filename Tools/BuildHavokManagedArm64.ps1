param(
    [Parameter(Mandatory = $true)] [string] $UnityEditorDirectory
)

# Havok.Physics carries three sequential structs whose size depends on pointer width:
#   HpBlockStreamRange / HpLinkedRange / HpCsContactJacRange
# The ARMv7 player needs 12/16/32 bytes; every LP64 target (desktop x86_64 and Android
# ARM64) needs 16/32/48.  Assets/Plugins/Havok.Physics.dll already holds the LP64
# values, so the ARM64 Android build reuses it verbatim.  This script asserts that
# layout and publishes a checked-in copy so an Android build never silently picks up
# an ARMv7-shaped assembly.

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$source = Join-Path $project 'Assets/Plugins/Havok.Physics.dll'
$output = Join-Path $project 'Tools/HavokAndroid64/Havok.Physics.dll'

if ((Get-FileHash -LiteralPath $source).Hash -ne 'E138E4FD284C165C066438EF85FE347932101DE98152EFB713F4FE167F089757') {
    throw 'The Havok source assembly changed. Recheck the ARM64 (LP64) layouts before regenerating the Android copy.'
}

Add-Type -Path (Join-Path $UnityEditorDirectory 'Data/Managed/Unity.Cecil.dll')
$assembly = [Mono.Cecil.ModuleDefinition]::ReadModule($source)
try {
    foreach ($layout in @(
        @{ Name = 'HpBlockStreamRange'; Size = 16 },
        @{ Name = 'HpLinkedRange'; Size = 32 },
        @{ Name = 'HpCsContactJacRange'; Size = 48 }
    )) {
        $type = $assembly.GetType('Havok.Physics.' + $layout.Name)
        if ($null -eq $type -or -not $type.IsSequentialLayout -or $type.ClassSize -ne $layout.Size) {
            throw "ARM64 layout mismatch for $($layout.Name): expected $($layout.Size), found $($type.ClassSize)"
        }
    }
}
finally {
    $assembly.Dispose()
}

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $output) | Out-Null
Copy-Item -LiteralPath $source -Destination $output -Force
Write-Output $output
