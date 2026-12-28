package com.example.shop

import kotlin.math.max

/** An order. */
@Serializable
data class Order(
    val id: String,
    val items: List<Item> = emptyList(),
) : Comparable<Order> {
    val total: Double
        get() = items.sumOf { it.price }

    private var note = "x { not a block"

    override fun compareTo(other: Order): Int =
        total.compareTo(other.total)

    fun add(item: Item): Order {
        return copy(items = items + item)
    }

    companion object {
        const val MAX = 10
        fun empty() = Order("")
    }
}

sealed interface Event {
    fun describe(): String
}

object Registry {
    private val orders = mutableMapOf<String, Order>()
    fun register(o: Order) { orders[o.id] = o }
}

enum class Status { OPEN, PAID }

typealias Handler = (Order) -> Unit

fun <T> List<T>.second(): T = this[1]

val defaultOrder = Order("default")

suspend fun load(id: String): Order? {
    val raw = """
        { "id": "$id" }
    """
    return null
}
