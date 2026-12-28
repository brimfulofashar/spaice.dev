func makeOrder() -> Order {
    return Order(store: Store())
}

class Desk {
    let orders: Repository<Order>

    func run(all: [Order], ticket: Ticket, boxed: Any, maybe: Order?) {
        let a = Order(store: Store())
        a.refund() // => Order.refund
        makeOrder().refund() // => makeOrder, Order.refund
        a.duplicate().refund() // => Order.duplicate, Order.refund
        a.store.stash(a) // => Order.store, Store.stash
        ticket.refund() // => Ticket.refund
        for o in all { o.refund() } // => Order.refund
        all.filter { $0.total > 3 }.first?.refund() // => Order.total, Order.refund
        all.forEach { o in o.refund() } // => Order.refund
        print("total \(a.total)") // => Order.total
        orders.load(1).refund() // => Desk.orders, Repository.load, Order.refund
        RushOrder(store: Store()).refund() // => Order.refund
        a.discounted(5).refund() // => Order.discounted, Order.refund
        if let sure = maybe { sure.refund() } // => Order.refund
        (boxed as! Ticket).cancel() // => Ticket.cancel
        let refund = 1
        print(refund) // => none
    }
}
