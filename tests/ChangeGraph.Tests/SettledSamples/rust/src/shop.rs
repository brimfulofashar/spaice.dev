pub struct Order {
    pub total: u32,
}

impl Order {
    pub fn refund(&self) -> &Order {
        self
    }
}

pub struct Ticket;

impl Ticket {
    pub fn tear(&self) {}
}

pub struct Bill {
    pub order: Order,
    pub cents: u32,
    pub after: Option<Box<Bill>>,
}

pub enum Step {
    Paid(Bill),
    Sent { to: Ticket, days: u32 },
    Open,
}

pub struct Wrapped(pub Order, pub Ticket);
