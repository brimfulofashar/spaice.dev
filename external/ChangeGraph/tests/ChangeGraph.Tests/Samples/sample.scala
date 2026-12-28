package shop

import scala.collection.mutable

/** An order. */
@SerialVersionUID(1L)
case class Order(id: String, items: List[Item] = Nil) extends Base {
  val total: Double = items.map(_.price).sum
  private var note = "x { not a block"
  lazy val tax = total * 0.2

  def add(item: Item): Order =
    copy(items = items :+ item)

  def describe: String = {
    s"Order $id with ${items.size} items"
  }

  override def toString(): String = id
}

object Order {
  def empty: Order = Order("")
  implicit val ordering: Ordering[Order] = Ordering.by(_.total)
}

sealed trait Event {
  def describe(): String
}

trait Repo[T] {
  def get(id: String): Option[T]
}

enum Status {
  case Open, Paid
}

type Handler = Order => Unit

def helper(x: Int): Int = x * 2
