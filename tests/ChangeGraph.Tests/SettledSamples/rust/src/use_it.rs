use std::collections::HashMap;
use std::path::Path;
use std::sync::{mpsc, Arc, Mutex};

use crate::shop::{Bill, Order, Step, Ticket, Wrapped};

fn both() -> (Order, Ticket) {
    unimplemented!()
}

fn tried() -> Result<Bill, String> {
    unimplemented!()
}

fn apart(bill: Bill, all: HashMap<String, Bill>, pairs: Vec<(Order, Ticket)>, wrapped: Wrapped) -> Result<(), String> {
    let (order, ticket) = both(); // => both
    order.refund(); // => Order.refund
    ticket.tear(); // => Ticket.tear
    both().1.tear(); // => both, Ticket.tear
    wrapped.1.tear(); // => Ticket.tear
    let Wrapped(one, other) = wrapped;
    other.tear(); // => Ticket.tear
    for (first, second) in &pairs {
        second.tear(); // => Ticket.tear
    }
    for (key, value) in &all {
        value.order.refund(); // => Bill.order, Order.refund
    }
    for (n, (first, second)) in pairs.iter().enumerate() {
        first.refund(); // => Order.refund
    }
    for value in all.values() {
        value.order.refund(); // => Bill.order, Order.refund
    }
    if let Some(found) = all.get("a") {
        found.order.refund(); // => Bill.order, Order.refund
    }
    tried()?.order.refund(); // => tried, Bill.order, Order.refund
    let Ok(shown) = tried() else { return Ok(()) }; // => tried
    shown.order.refund(); // => Bill.order, Order.refund
    let Bill { order: held, cents, .. } = bill; // => Bill.cents, Bill.order
    held.refund(); // => Order.refund
    Ok(())
}

fn matched(step: Step, bill: &Bill) -> u32 {
    match step {
        Step::Paid(Bill { order, cents: text, .. }) if text > 1 => order.refund().total, // => Step.Paid, Bill.cents, Bill.order, Order.refund, Order.total
        Step::Paid(kind) => kind.order.refund().total, // => Step.Paid, Bill.order, Order.refund, Order.total
        Step::Sent { to, days: label } => { // => Step.Sent
            to.tear(); // => Ticket.tear
            label
        }
        Step::Open => 1, // => Step.Open
    };
    match &bill.after { // => Bill.after
        Some(ready) => ready.order.total, // => Bill.order, Order.total
        None => 0,
    }
}

fn lambdas(bills: Vec<Bill>, asked: impl Fn() -> Bill, told: &dyn Fn(&Bill) -> Order) {
    asked().order.refund(); // => Bill.order, Order.refund
    told(&asked()).refund(); // => Order.refund
    bills.iter().map(|b| &b.order).next().unwrap().refund(); // => Bill.order, Order.refund
    bills.iter().map(|b| (&b.order, b.cents)).for_each(|(first, second)| { first.refund(); }); // => Bill.cents, Bill.order, Order.refund
    bills.iter().fold(0, |sum, b| sum + b.cents); // => Bill.cents
    bills.iter().filter_map(|b| b.after.as_ref()).for_each(|b| { b.order.refund(); }); // => Bill.after, Bill.order, Order.refund
    bills.iter().max_by_key(|b| b.cents).unwrap().order.refund(); // => Bill.cents, Bill.order, Order.refund
    bills.iter().zip(bills.iter()).next().unwrap().1.order.refund(); // => Bill.order, Order.refund
    let shared = Arc::new(Mutex::new(asked()));
    shared.lock().unwrap().order.refund(); // => Bill.order, Order.refund
}

fn library(path: &Path) {
    println!("{:?}", path.parent());
    let (sender, receiver) = mpsc::channel::<u32>();
    sender.send(1).unwrap();
    println!("{:?}", receiver.recv());
    fn told(ready: u32) -> u32 {
        ready
    }
    told(1);
}
