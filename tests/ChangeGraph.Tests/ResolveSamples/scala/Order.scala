package shop.orders

class Store {
  def stash(order: Order): Order = order
}

class Order(val store: Store, val total: Int) {
  def refund(): Order = {
    store.stash(this) // => Order.store, Store.stash
  }

  def duplicate() = new Order(store, total) // => Order.store, Order.total
}

class RushOrder extends Order(new Store, 1)

class Ticket {
  def refund(): Unit = {}

  def cancel(): Unit = {}
}

trait Repository[T] {
  def load(id: Int): T
}
