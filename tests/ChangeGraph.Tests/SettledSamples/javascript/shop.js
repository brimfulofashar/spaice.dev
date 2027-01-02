class Order {
  constructor() {
    this.total = 0
  }
  refund() {
    return this
  }
}

class Ticket {
  tear() {}
}

class Bill {
  constructor() {
    this.order = new Order()
    this.cents = 1
  }
}

class Failed extends Error {
  constructor() {
    super('failed')
    this.order = new Order()
  }
}

module.exports = { Order, Ticket, Bill, Failed }
