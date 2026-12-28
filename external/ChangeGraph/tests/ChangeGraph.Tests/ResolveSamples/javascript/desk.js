const { Order, RushOrder: Rush, Legacy, makeOrder } = require('./order')
const orders = require('./order')

function settle(order) {
  order.refund() // => Order.refund?
}

/** @param {Order} order */
function audit(order) {
  order.refund() // => Order.refund
}

function run(unknown) {
  const a = new Order()
  a.refund() // => Order.refund
  makeOrder().refund() // => makeOrder, Order.refund
  a.duplicate().refund() // => Order.duplicate, Order.refund
  a.store.stash(a) // => Order.store, Store.stash
  const t = new orders.Ticket()
  t.refund() // => Ticket.refund
  settle(a) // => settle
  for (const o of [a]) o.refund() // => Order.refund
  ;[a].filter(o => o.total > 3)[0].refund() // => Order.total, Order.refund
  console.log(`total ${a.total}`) // => Order.total
  new Rush().refund() // => Order.refund
  new Legacy().ticket.cancel() // => Legacy, Legacy.ticket, Ticket.cancel
  unknown.duplicate() // => Order.duplicate?
  let later
  later = new Order()
  later.refund() // => Order.refund
  if (unknown instanceof Order) unknown.refund() // => Order.refund
  const refund = 1
  console.log(refund) // => none
}
