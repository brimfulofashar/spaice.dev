import 'order.dart';

Order makeOrder() => Order(Store());

class Desk {
  final Repository<Order> orders;

  Desk(this.orders);

  void run(List<Order> all, Ticket ticket, Object boxed) {
    var a = Order(Store());
    a.refund(); // => Order.refund
    makeOrder().refund(); // => makeOrder, Order.refund
    a.duplicate().refund(); // => Order.duplicate, Order.refund
    a.store.stash(a); // => Order.store, Store.stash
    ticket.refund(); // => Ticket.refund
    for (final o in all) o.refund(); // => Order.refund
    all.where((o) => o.total > 3).first.refund(); // => Order.total, Order.refund
    print('total ${a.total}'); // => Order.total
    orders.load(1).refund(); // => Desk.orders, Repository.load, Order.refund
    RushOrder().refund(); // => Order.refund
    a..refund()..duplicate(); // => Order.refund, Order.duplicate
    a.discounted(5).refund(); // => Order.discounted, Order.refund
    (boxed as Ticket).cancel(); // => Ticket.cancel
    var refund = 1;
    print(refund); // => none
  }
}
