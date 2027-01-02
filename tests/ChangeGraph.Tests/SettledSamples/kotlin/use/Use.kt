package use

import java.io.File
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import shop.*

class Use {
    private fun both(): Pair<Order, Ticket> = Order(1) to Ticket()

    fun apart(bill: Bill, pairs: List<Pair<Order, Ticket>>, all: Map<String, Bill>) {
        val (order, ticket) = both() // => Use.both
        order.refund() // => Order.refund
        ticket.tear() // => Ticket.tear
        both().second.tear() // => Use.both, Ticket.tear
        val (held, cents, after) = bill
        held.refund() // => Order.refund
        after?.order?.refund() // => Bill.order, Order.refund
        for ((one, other) in pairs) other.tear() // => Ticket.tear
        pairs.forEach { (one, other) -> one.refund() } // => Order.refund
        for ((key, value) in all) value.order.refund() // => Bill.order, Order.refund
        for ((n, text) in pairs.withIndex()) text.second.tear() // => Ticket.tear
        all.forEach { (key, value) -> value.order.refund() } // => Bill.order, Order.refund
        all.entries.first().value.order.refund() // => Bill.order, Order.refund
        all["a"]?.order?.refund() // => Bill.order, Order.refund
    }

    fun match(step: Step, boxed: Any) {
        when (step) {
            is Paid -> step.bill.order.refund() // => Bill.order, Order.refund, Paid.bill
            is Sent -> step.to.tear() // => Sent.to, Ticket.tear
        }
        when (val found = boxed) {
            is Ticket -> found.tear() // => Ticket.tear
            else -> println(found)
        }
        if (boxed is Bill && boxed.cents > 1) boxed.order.refund() // => Bill.cents, Bill.order, Order.refund
        if (boxed !is Ticket) return
        boxed.tear() // => Ticket.tear
    }

    fun lambdas(bills: List<Bill>, told: (Bill) -> Unit, asked: () -> Bill, pick: ((Bill) -> Order) -> Unit) {
        asked().order.refund() // => Bill.order, Order.refund
        told(asked())
        pick { it.order.refund() } // => Bill.order, Order.refund
        bills.map { it.order }.first().refund() // => Bill.order, Order.refund
        bills.map { it.order to it.cents }.first().first.refund() // => Bill.cents, Bill.order, Order.refund
        bills.associateBy { it.cents }.values.first().order.refund() // => Bill.cents, Bill.order, Order.refund
        bills.groupBy { it.cents }.forEach { (key, value) -> value.first().order.refund() } // => Bill.cents, Bill.order, Order.refund
        bills.fold(0) { sum, b -> sum + b.cents } // => Bill.cents
        bills.sortedBy { it.cents }.maxByOrNull { b -> b.cents }?.order?.refund() // => Bill.cents, Bill.order, Order.refund
        bills.zip(bills).first().second.order.refund() // => Bill.order, Order.refund
        bills.first().let { b -> b.order.refund() } // => Bill.order, Order.refund
        bills.first().also { it.order.refund() }.apply { order.refund() } // => Bill.order, Order.refund
        val telling: (Bill) -> Unit = { it.order.refund() } // => Bill.order, Order.refund
        bills.mapNotNull { b -> b.after?.order }.forEachIndexed { n, o -> o.refund() } // => Bill.after, Bill.order, Order.refund
    }

    fun library(file: File, scope: CoroutineScope) {
        println(file.parentFile.readText())
        scope.launch { println(1) }.cancel()
        try {
            both() // => Use.both
        } catch (e: Failed) {
            e.order.refund() // => Failed.order, Order.refund
            println(e.message)
        }

        fun told(ready: Int) = ready
        told(1)
    }
}
