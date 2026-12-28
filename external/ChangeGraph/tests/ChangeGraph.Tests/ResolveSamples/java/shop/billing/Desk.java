package shop.billing;

import java.util.List;
import shop.orders.*;

public class Desk {
    private Repository<Order> orders;

    static Order makeOrder() {
        return new Order();
    }

    void run(List<Order> all, Ticket ticket, Object boxed) {
        Order a = new Order();
        a.refund(); // => Order.refund
        makeOrder().refund(); // => Desk.makeOrder, Order.refund
        var b = a.duplicate(); // => Order.duplicate
        b.refund(); // => Order.refund
        a.store.stash(a); // => Order.store, Store.stash
        ticket.refund(); // => Ticket.refund
        for (Order o : all) o.refund(); // => Order.refund
        for (var o : all) o.refund(); // => Order.refund
        all.stream().filter(o -> o.refund() != null).toList(); // => Order.refund
        orders.load(1).refund(); // => Desk.orders, Repository.load, Order.refund
        new RushOrder().refund(); // => Order.refund
        new RushOrder().duplicate(); // => RushOrder.duplicate
        ((Ticket) boxed).cancel(); // => Ticket.cancel
        int refund = 1;
        System.out.println(refund); // => none
    }
}
