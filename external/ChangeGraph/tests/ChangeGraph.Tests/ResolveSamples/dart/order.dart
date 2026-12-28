class Store {
  Order stash(Order order) {
    return order;
  }
}

class Order {
  Store store;
  int total = 0;

  Order(this.store);

  Order refund() {
    return store.stash(this); // => Order.store, Store.stash
  }

  Order duplicate() => Order(store); // => Order.store
}

class RushOrder extends Order {
  RushOrder() : super(Store());
}

class Ticket {
  void refund() {}

  void cancel() {}
}

abstract class Repository<T> {
  T load(int id);
}

extension Discounts on Order {
  Order discounted(int percent) => this;
}
