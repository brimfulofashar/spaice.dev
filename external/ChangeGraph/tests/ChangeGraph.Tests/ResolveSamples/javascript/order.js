class Store {
  stash(order) {
    return order
  }
}

class Order {
  constructor(store) {
    this.store = new Store()
    this.total = 0
  }

  refund() {
    return this.store.stash(this) // => Order.store, Store.stash
  }

  duplicate() {
    return new Order()
  }
}

class RushOrder extends Order {}

class Ticket {
  refund() {}

  cancel() {}
}

function Legacy() {
  this.ticket = new Ticket()
}

Legacy.prototype.close = function () {
  return this.ticket.cancel() // => Legacy.ticket, Ticket.cancel
}

const makeOrder = () => new Order()

module.exports = { Order, Store, RushOrder, Ticket, Legacy, makeOrder }
