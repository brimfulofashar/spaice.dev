package shop.orders

class Store {
    fun stash(order: Order): Order = order
}

open class Order(val store: Store, var total: Int = 0) {
    fun refund(): Order {
        return store.stash(this) // => Order.store, Store.stash
    }

    fun duplicate() = Order(store) // => Order.store

    companion object {
        fun empty2(): Order = Order(Store())
    }
}

class RushOrder : Order(Store())

class Ticket {
    fun refund() {}
    fun cancel() {}
}

interface Repository<T> {
    fun load(id: Int): T
    fun everything(): List<T>
}

fun Order.discounted(percent: Int): Order = this
