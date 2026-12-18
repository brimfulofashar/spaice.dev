# Deployment helpers
Set-StrictMode -Version Latest

$Version = "1.0"
$Settings = @{ Env = "prod"; Retries = 3 }

<#
.SYNOPSIS
Builds the project { not a block }
#>
function Invoke-Build {
    param(
        [string]$Path = ".",
        [switch]$Clean
    )
    if ($Clean) { Remove-Item -Recurse "$Path/bin" }
    Write-Host "Building $Path"
}

function Get-Thing([int]$Id) {
    return @"
Thing $Id { not a block
"@
}

class Deployer {
    [string]$Target
    [int]$Retries = 3

    Deployer([string]$target) {
        $this.Target = $target
    }

    [void] Run() {
        Write-Host "Deploying to $($this.Target)"
    }
}

enum Stage {
    Dev
    Prod
}

filter Select-Even { if ($_ % 2 -eq 0) { $_ } }
