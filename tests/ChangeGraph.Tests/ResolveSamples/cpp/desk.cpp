#include <memory>
#include "order.h"

using namespace shop;

Order* make_order() {
    return new Order(1);
}

void run(std::vector<Order*>& all, Ticket& ticket, Repository<Order>& book) {
    Order a(1);
    a.refund(); // => Order.refund
    make_order()->refund(); // => make_order, Order.refund
    a.duplicate().refund(); // => Order.duplicate, Order.refund
    a.store->stash(&a); // => Order.store, Store.stash
    ticket.refund(); // => Ticket.refund
    for (auto* o : all) {
        o->refund(); // => Order.refund
    }
    all[0]->refund(); // => Order.refund
    book.load(1).refund(); // => Repository.load, Order.refund
    auto held = std::make_unique<Order>(1);
    held->refund(); // => Order.refund
    shop::RushOrder rush;
    rush.refund(); // => Order.refund
    int refund = 1;
    printf("%d", refund); // => none
}
