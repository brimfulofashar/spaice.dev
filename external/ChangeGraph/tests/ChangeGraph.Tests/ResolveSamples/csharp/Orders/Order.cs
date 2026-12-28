namespace Shop.Orders;

public class Store
{
    public Order Stash(Order order) { return order; }
}

public class Order
{
    public Store Store { get; set; } = new();
    public int Total;

    public Order Refund()
    {
        return Store.Stash(this); // => Order.Store, Store.Stash
    }

    public Order Duplicate() => new Order { Total = Total }; // => Order.Total
}

public class RushOrder : Order
{
}

public class Ticket
{
    public void Refund() { }
    public void Cancel() { }
}

public class Repository<T>
{
    public T Load(int id) => default!;
    public List<T> Everything() => new();
}

public static class OrderExtensions
{
    public static Order Discounted(this Order order, int percent) => order;
}
