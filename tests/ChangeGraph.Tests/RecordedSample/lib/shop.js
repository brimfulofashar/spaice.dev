'use strict'
class Order {
  total = 3
  refund () { return this.total }
}
class Bill extends Map {
  static kind = 'bill'
  constructor (order) { super(); this.order = order }
  get cents () { return 1 }
}
class Journal {
  log (text, { bill, n = 1 }) { return bill.cents + n + text.length }
}
function Old (order) { this.order = order }
Old.prototype.pay = function (by) { return by.order }
const held = { told (text, { bill, n = 1 }) { return bill.cents + n } }
module.exports = {
  Order,
  Bill,
  Journal,
  Old,
  held,
  pay: async (bill, ...rest) => bill.order.refund() + rest.length,
  each: list => list.map(x => x.cents),
  mix: (a, { b: { c }, ...more } = {}) => ({ a, c: c.cents, more }),
}
