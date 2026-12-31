using Shop.Orders;

namespace Shop.Billing;

public class Desk
{
    private readonly Repository<Order> _orders = new();

    public static Order MakeOrder() => new Order();

    public void Run(List<Order> all, Ticket ticket)
    {
        var a = new Order();
        a.Refund(); // => Order.Refund
        MakeOrder().Refund(); // => Desk.MakeOrder, Order.Refund
        a.Duplicate().Refund(); // => Order.Duplicate, Order.Refund
        a.Store.Stash(a); // => Order.Store, Store.Stash
        ticket.Refund(); // => Ticket.Refund
        foreach (var o in all) o.Refund(); // => Order.Refund
        all.Where(o => o.Total > 3).First().Refund(); // => Order.Total, Order.Refund
        var text = $"total {a.Total:N2}"; // => Order.Total
        _orders.Load(1).Refund(); // => Desk._orders, Repository.Load, Order.Refund
        _orders.Everything().ForEach(o => o.Refund()); // => Desk._orders, Repository.Everything, Order.Refund
        new RushOrder().Refund(); // => Order.Refund
        a.Discounted(5).Refund(); // => OrderExtensions.Discounted, Order.Refund
        object boxed = a;
        if (boxed is Ticket t) t.Cancel(); // => Ticket.Cancel
        var Refund = 1;
        Console.WriteLine(Refund); // => none
    }
}
