package use

import java.nio.file.Path
import scala.concurrent.Future
import scala.concurrent.ExecutionContext.Implicits.global
import shop._

class Use {
  def both(): (Order, Ticket) = ???

  def apart(bill: Bill, all: Map[String, Bill], pairs: List[(Order, Ticket)]): Unit = {
    val (order, ticket) = both() // => Use.both
    order.refund() // => Order.refund
    ticket.tear() // => Ticket.tear
    both()._2.tear() // => Use.both, Ticket.tear
    val Bill(held, cents, after) = bill
    held.refund() // => Order.refund
    for ((first, second) <- pairs) second.tear() // => Ticket.tear
    for ((key, value) <- all) value.order.refund() // => Bill.order, Order.refund
    pairs.foreach { case (first, second) => second.tear() } // => Ticket.tear
    for { found <- pairs; text = found._2 } text.tear() // => Ticket.tear
    for { (one, _) <- pairs if one.total > 1 } yield one.refund() // => Order.refund, Order.total
    pairs.zipWithIndex.foreach { case ((first, second), n) => first.refund() } // => Order.refund
    all.get("a").foreach(_.order.refund()) // => Bill.order, Order.refund
  }

  def matched(step: Step, boxed: Any): Unit = {
    step match {
      case Paid(Bill(shown, c, _)) if c > 1 => shown.refund() // => Order.refund
      case Paid(kind) => kind.order.refund() // => Bill.order, Order.refund
      case Sent(to, _) => to.tear() // => Ticket.tear
    }
    boxed match {
      case label: Ticket => label.tear() // => Ticket.tear
      case Some(ready: Bill) => ready.order.refund() // => Bill.order, Order.refund
      case whole @ Bill(_, _, _) => whole.order.refund() // => Bill.order, Order.refund
      case _ =>
    }
  }

  def lambdas(bills: List[Bill], asked: () => Bill, told: Bill => Order, pick: (Bill => Order) => Unit): Unit = {
    asked().order.refund() // => Bill.order, Order.refund
    told(asked()).refund() // => Order.refund
    pick(b => b.order.refund()) // => Bill.order, Order.refund
    bills.map(_.order).head.refund() // => Bill.order, Order.refund
    bills.map(b => (b.order, b.cents)).head._1.refund() // => Bill.cents, Bill.order, Order.refund
    bills.foldLeft(0)((sum, b) => sum + b.cents) // => Bill.cents
    bills.sortBy(_.cents).maxBy(b => b.cents).order.refund() // => Bill.cents, Bill.order, Order.refund
    bills.groupBy(_.cents).foreach { case (key, value) => value.head.order.refund() } // => Bill.cents, Bill.order, Order.refund
    bills.flatMap(_.after).head.order.refund() // => Bill.after, Bill.order, Order.refund
    bills.zip(bills).head._2.order.refund() // => Bill.order, Order.refund
    bills.collect { case Bill(o, _, _) => o }.head.refund() // => Order.refund
    val telling: Bill => Order = b => b.order.refund() // => Bill.order, Order.refund
  }

  def library(path: Path): Unit = {
    println(path.getParent())
    Future(1).onComplete(println)
    try both() // => Use.both
    catch {
      case e: Failed => e.order.refund(); println(e.getMessage()) // => Failed.order, Order.refund
      case e: Exception => println(e.getMessage())
    }
    def told(ready: Int) = ready
    told(1)
  }
}
