package shop

class Order(val total: Int) {
    fun refund(): Order = this
}

class Ticket {
    fun tear() {}
}

data class Bill(val order: Order, val cents: Int, val after: Bill? = null)

sealed interface Step
data class Paid(val bill: Bill) : Step
data class Sent(val to: Ticket, val days: Int) : Step

class Failed(val order: Order) : RuntimeException()
