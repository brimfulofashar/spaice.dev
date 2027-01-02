package shop

class Order(val total: Int) {
  def refund(): Order = this
}

class Ticket {
  def tear(): Unit = {}
}

case class Bill(order: Order, cents: Int, after: Option[Bill])

sealed trait Step
case class Paid(bill: Bill) extends Step
case class Sent(to: Ticket, days: Int) extends Step

class Failed(val order: Order) extends RuntimeException
