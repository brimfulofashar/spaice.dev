. ./Order.ps1

function Invoke-Settle($order) {
    $order.Refund() # => Order.Refund?
}

function Invoke-Desk {
    param([Order[]]$All, [Ticket]$Ticket, $Unknown)
    $a = [Order]::new()
    $a.Refund() # => Order.Refund
    $a.Store.Stash($a) # => Order.Store, Store.Stash
    $b = New-ShopOrder # => New-ShopOrder
    $b.Refund() # => Order.Refund
    $Ticket.Refund() # => Ticket.Refund
    foreach ($o in $All) {
        $o.Refund() # => Order.Refund
    }
    Invoke-Settle $a # => Invoke-Settle
    Write-Host "total $($a.Total)" # => Order.Total
    (New-Object RushOrder).Refund() # => Order.Refund
    Write-Host Invoke-Settle # => none
}
