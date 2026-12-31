package shop.billing

import shop.orders.{Order, Repository, RushOrder, Store, Ticket}

object Desk {
  def makeOrder(): Order = new Order(new Store, 1)
}

class Desk(orders: Repository[Order]) {
  def run(all: List[Order], ticket: Ticket, boxed: Any): Unit = {
    val a = new Order(new Store, 1)
    a.refund() // => Order.refund
    Desk.makeOrder().refund() // => Desk.makeOrder, Order.refund
    a.duplicate().refund() // => Order.duplicate, Order.refund
    a.store.stash(a) // => Order.store, Store.stash
    ticket.refund() // => Ticket.refund
    for (o <- all) o.refund() // => Order.refund
    all.filter(_.total > 3).head.refund() // => Order.total, Order.refund
    all.foreach(o => o.refund()) // => Order.refund
    println(s"total ${a.total}") // => Order.total
    orders.load(1).refund() // => Desk.orders, Repository.load, Order.refund
    new RushOrder().refund() // => Order.refund
    boxed match {
      case t: Ticket => t.cancel() // => Ticket.cancel
    }
    val refund = 1
    println(refund) // => none
  }
}
