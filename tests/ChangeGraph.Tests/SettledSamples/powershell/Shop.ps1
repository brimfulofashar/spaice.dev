class Order {
    [int]$Total = 0
    [Order] Refund() { return $this }
}

class Bill {
    [Order]$Order = [Order]::new()
    [int]$Cents = 1
}
