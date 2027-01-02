import Foundation

class Use {
    func both() -> (order: Order, slip: Ticket) { fatalError() }
    func pair() -> (Order, Ticket) { fatalError() }

    func apart(all: [String: Bill], pairs: [(Order, Ticket)]) {
        both().slip.tear() // => Use.both, Ticket.tear
        pair().1.tear() // => Use.pair, Ticket.tear
        let (order, ticket) = pair() // => Use.pair
        order.refund() // => Order.refund
        ticket.tear() // => Ticket.tear
        for (first, second) in pairs { second.tear() } // => Ticket.tear
        for (key, value) in all { value.order.refund() } // => Bill.order, Order.refund
        for (n, found) in pairs.enumerated() { found.1.tear() } // => Ticket.tear
        for text in all.values { text.order.refund() } // => Bill.order, Order.refund
        guard let shown = all["a"] else { return }
        shown.order.refund() // => Bill.order, Order.refund
    }

    func match(step: Step, boxed: Any) {
        switch step {
        case .paid(let kind) where kind.cents > 1: // => Step.paid, Bill.cents
            kind.order.refund() // => Bill.order, Order.refund
        case let .paid(label): // => Step.paid
            label.order.refund() // => Bill.order, Order.refund
        case .sent(let to, _): // => Step.sent
            to.tear() // => Ticket.tear
        case .open: // => Step.open
            break
        }
        switch boxed {
        case let ready as Ticket: ready.tear() // => Ticket.tear
        default: break
        }
        if let found = boxed as? Bill, found.cents > 1 { found.order.refund() } // => Bill.cents, Bill.order, Order.refund
    }

    func lambdas(bills: [Bill], asked: () -> Bill, told: (Bill) -> Order, pick: ((Bill) -> Order) -> Void) {
        asked().order.refund() // => Bill.order, Order.refund
        told(asked()).refund() // => Order.refund
        pick { $0.order.refund() } // => Bill.order, Order.refund
        bills.map { $0.order }.first?.refund() // => Bill.order, Order.refund
        bills.map { ($0.order, $0.cents) }.forEach { first, second in first.refund() } // => Bill.cents, Bill.order, Order.refund
        bills.reduce(0) { sum, b in sum + b.cents } // => Bill.cents
        bills.sorted { $0.cents < $1.cents }.first?.order.refund() // => Bill.cents, Bill.order, Order.refund
        bills.max(by: { a, b in a.cents < b.cents })?.order.refund() // => Bill.cents, Bill.order, Order.refund
        bills.flatMap { $0.after }.first?.order.refund() // => Bill.after, Bill.order, Order.refund
        bills.compactMap { b in b.after.first }.forEach { $0.order.refund() } // => Bill.after, Bill.order, Order.refund
        zip(bills, bills).forEach { one, other in other.order.refund() } // => Bill.order, Order.refund
        Dictionary(grouping: bills) { $0.cents }.values.first?.first?.order.refund() // => Bill.cents, Bill.order, Order.refund
        let telling: (Bill) -> Void = { b in b.order.refund() } // => Bill.order, Order.refund
    }

    func library(url: URL) {
        print(url.path)
        URLSession.shared.dataTask(with: url) { data, answer, error in
            print(error?.localizedDescription ?? "")
        }.resume()
        do {
            try risky() // => Use.risky
        } catch let failed as Failed {
            failed.order.refund() // => Failed.order, Order.refund
        } catch {
            print(error.localizedDescription)
        }
        func told(_ ready: Int) -> Int { return ready }
        print(told(1))
    }

    func risky() throws {}
}
