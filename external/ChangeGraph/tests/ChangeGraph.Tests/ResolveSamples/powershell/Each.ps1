function Get-Open { 3 }

function Close-All {
    foreach ($o in Get-Open) { $o } # => Get-Open
}
