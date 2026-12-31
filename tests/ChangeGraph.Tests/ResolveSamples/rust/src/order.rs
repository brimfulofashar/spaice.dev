pub struct Store {
    name: String,
}

impl Store {
    pub fn stash(&self, order: Order) -> Order {
        order
    }
}

pub struct Order {
    pub store: Box<Store>,
    pub total: u32,
}

impl Order {
    pub fn open(store: Store) -> Self {
        Order { store: Box::new(store), total: 0 } // => Order.store, Order.total
    }

    pub fn refund(self) -> Order {
        self.store.stash(self) // => Order.store, Store.stash
    }

    pub fn duplicate(&self) -> Option<Order> {
        None
    }
}

pub trait Priced {
    fn price(&self) -> u32;
}

impl Priced for Order {
    fn price(&self) -> u32 {
        self.total // => Order.total
    }
}

pub struct Ticket;

impl Ticket {
    pub fn refund(&self) {}

    pub fn cancel(&self) {}
}

pub struct Repository<T> {
    items: Vec<T>,
}

impl<T> Repository<T> {
    pub fn load(&self, id: u32) -> Option<T> {
        None
    }
}
