class Store {
    [Order] Stash([Order]$order) {
        return $order
    }
}

class Order {
    [Store]$Store = [Store]::new()
    [int]$Total = 0

    [Order] Refund() {
        return $this.Store.Stash($this) # => Order.Store, Store.Stash
    }
}

class RushOrder : Order {
}

class Ticket {
    [void] Refund() {
    }
}

function New-ShopOrder {
    return [Order]::new()
}
