package shop.orders;

public class Order {
    public Store store = new Store();
    int total;

    public Order refund() {
        return store.stash(this); // => Order.store, Store.stash
    }

    public Order duplicate() {
        return new Order();
    }
}
