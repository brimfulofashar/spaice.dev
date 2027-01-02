. ./Shop.ps1

$SafeNames = @('a')

function Show-Name { $SafeNames[0] } # => SafeNames

# every call gives it a bill
function Close-Bill($Bill) { $Bill.Order.Refund() } # => Bill.Order, Order.Refund

function Use-It {
    param([Bill[]]$Bills, [hashtable]$Options)
    $Bills | ForEach-Object { $_.Order.Refund() } # => Bill.Order, Order.Refund
    $Bills | Where-Object { $_.Cents -gt 1 } | ForEach-Object { $_.Order.Refund() } # => Bill.Cents, Bill.Order, Order.Refund
    ($Bills | Sort-Object { $_.Cents })[0].Order.Refund() # => Bill.Cents, Bill.Order, Order.Refund
    $held = @{ First = [Bill]::new() }
    $held.First.Order.Refund() # => Bill.Order, Order.Refund
    $shown = [PSCustomObject]@{ Text = 'a'; Kind = 2 }
    $shown.Text + $shown.Kind
    Close-Bill ([Bill]::new()) # => Close-Bill
    Get-ChildItem | ForEach-Object { $_.FullName }
    $file = [System.IO.File]::OpenRead('a')
    $file.Dispose()
    try { Get-Item a } catch { $_.Exception.Message }
    foreach ($entry in $Options.GetEnumerator()) { $entry.Key + $entry.Value }
}

Export-ModuleMember -Function Use-It, Show-Name # => Use-It, Show-Name
