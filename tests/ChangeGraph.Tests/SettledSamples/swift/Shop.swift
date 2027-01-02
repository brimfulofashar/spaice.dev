class Order {
    var total = 0
    func refund() -> Order { return self }
}

class Ticket {
    func tear() {}
}

struct Bill {
    var order: Order
    var cents: Int
    var after: [Bill]
}

enum Step {
    case paid(Bill)
    case sent(to: Ticket, days: Int)
    case open
}

struct Failed: Error {
    var order: Order
}
