class Store {
    func stash(_ order: Order) -> Order {
        return order
    }
}

class Order {
    var store: Store
    var total = 0

    init(store: Store) {
        self.store = store // => Order.store
    }

    func refund() -> Order {
        return store.stash(self) // => Order.store, Store.stash
    }

    func duplicate() -> Order {
        Order(store: store) // => Order.store
    }
}

class RushOrder: Order {
}

struct Ticket {
    func refund() {}

    func cancel() {}
}

protocol Refundable {
    func refund() -> Order
}

extension Order: Refundable {
    func discounted(_ percent: Int) -> Order {
        return self
    }
}

class Repository<T> {
    func load(_ id: Int) -> T {
        fatalError()
    }
}
