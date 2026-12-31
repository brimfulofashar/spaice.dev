package shop.billing

import shop.orders.*

fun makeOrder(): Order = Order(Store())

class Desk(private val orders: Repository<Order>) {
    fun run(all: List<Order>, ticket: Ticket, boxed: Any) {
        val a = Order(Store())
        a.refund() // => Order.refund
        makeOrder().refund() // => makeOrder, Order.refund
        a.duplicate().refund() // => Order.duplicate, Order.refund
        a.store.stash(a) // => Order.store, Store.stash
        ticket.refund() // => Ticket.refund
        for (o in all) o.refund() // => Order.refund
        all.filter { it.total > 3 }.first().refund() // => Order.total, Order.refund
        all.forEach { o -> o.refund() } // => Order.refund
        println("total ${a.total} $a") // => Order.total
        orders.load(1).refund() // => Desk.orders, Repository.load, Order.refund
        RushOrder().refund() // => Order.refund
        a.discounted(5).refund() // => Order.discounted, Order.refund
        Order.empty2().refund() // => Order.empty2, Order.refund
        (boxed as Ticket).cancel() // => Ticket.cancel
        val refund = 1
        println(refund) // => none
    }
}
