use crate::order::{Order, Priced, Repository, Store, Ticket};

fn make_order(store: Store) -> Order {
    Order::open(store) // => Order.open
}

struct Desk {
    book: Repository<Order>,
}

impl Desk {
    fn run(&self, all: Vec<Order>, ticket: &Ticket, store: Store) {
        let a = Order::open(store); // => Order.open
        let text = format!("total {}", a.total); // => Order.total
        a.price(); // => Order.price
        make_order(store).refund(); // => make_order, Order.refund
        a.duplicate().unwrap().refund(); // => Order.duplicate, Order.refund
        ticket.refund(); // => Ticket.refund
        for o in all.iter() {
            o.refund(); // => Order.refund
        }
        all.iter().map(|o| o.price()).sum(); // => Order.price
        if let Some(found) = self.book.load(1) { // => Desk.book, Repository.load
            found.refund(); // => Order.refund
        }
        let refund = 1;
        println!("{}", refund); // => none
    }
}
