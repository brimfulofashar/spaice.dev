package shop;

public class Order {
    public int total;

    public Order refund() { return this; }

    public int getTotal() { return total; } // => Order.total
}
