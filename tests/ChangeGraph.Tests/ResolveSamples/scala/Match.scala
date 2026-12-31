package shop

import Status._
import shop.orders.Order

sealed trait Status

object Status {
  case class Paid(by: Order) extends Status
  case object Open extends Status
  val Limit = 3
}

class Ledger private (val first: Order, secret: Int) {
  def total(status: Status): Int = status match {
    case Paid(order) => order.total // => Order.total
    case _ => Limit + secret // => Status.Limit, Ledger.secret
  }

  def due(orders: List[Order]): List[Order] =
    orders filter { _.total > Limit } // => Order.total, Status.Limit

  def shout(orders: List[Order]): String = {
    import first._
    s"$store" + orders.map(_.total) // => Order.store, Order.total
  }
}
