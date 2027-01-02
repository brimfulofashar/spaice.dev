const Task = require('./base')

class Pay extends Task {
  constructor(...given) {
    super(...given)
  }

  exec(order) {
    order.refund() // => Order.refund
    return this.app.prefix // => App.prefix, Task.app
  }
}

module.exports = Pay
