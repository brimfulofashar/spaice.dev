struct Money {
    var amount: Int
    var shown: Visibility
}

enum Visibility {
    case everywhere
    case nowhere
}

enum Payment {
    case card(Order, limit: Int)
    case cash
}

struct Box<Item> {
    var item: Item

    func pay(with money: Money, shown: Visibility = .everywhere) -> Int { // => Visibility.everywhere
        return money.amount // => Money.amount
    }

    func pay(by order: Order) -> Int {
        return order.total // => Order.total
    }

    func each(_ body: (Order) -> Void) {
    }
}

extension Box where Item: Order {
    func close() {
        item.refund() // => Box.item, Order.refund
    }
}

class Till {
    var hidden: Visibility { .nowhere } // => Visibility.nowhere

    func use(box: Box<Order>, payment: Payment) {
        let a = Money(amount: 3, shown: .nowhere) // => Money.amount, Money.shown, Visibility.nowhere
        box.pay(with: a) // => Box.pay
        if a.shown == .everywhere { return } // => Money.shown, Visibility.everywhere
        box.each { $0.refund() } // => Box.each, Order.refund
        switch payment {
        case .card(let order, let limit): // => Payment.card
            order.duplicate() // => Order.duplicate
        case .cash: // => Payment.cash
            break
        }
        if case .card(let order, _) = payment { // => Payment.card
            order.refund() // => Order.refund
        }
    }
}
