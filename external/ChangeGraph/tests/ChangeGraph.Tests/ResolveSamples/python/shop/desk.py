from . import order as orders
from .order import Order, Repository, RushOrder as Rush, Store, Ticket


def make_order():
    return Order(Store())


def settle(order):
    order.refund()  # => Order.refund?


def run(everything: list[Order], book: Repository[Order]):
    a = Order(Store())
    a.refund()  # => Order.refund
    make_order().refund()  # => make_order, Order.refund
    a.duplicate().refund()  # => Order.duplicate, Order.refund
    a.store.stash(a)  # => Order.store, Store.stash
    a.ticket.cancel()  # => Order.ticket, Ticket.cancel
    t = Ticket()
    t.refund()  # => Ticket.refund
    settle(a)  # => settle
    for o in everything:
        o.refund()  # => Order.refund
    totals = [o.total for o in everything]  # => Order.total
    sorted(everything, key=lambda o: o.total)  # => Order.total?
    print(f"total {a.total:>10}")  # => Order.total
    book.load(1).refund()  # => Repository.load, Order.refund
    Rush(Store()).refund()  # => Order.refund
    orders.Ticket().cancel()  # => Ticket.cancel
    refund = 1
    print(refund)  # => none
