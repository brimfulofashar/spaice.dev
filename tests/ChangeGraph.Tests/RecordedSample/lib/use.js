const shop = require('./shop')
exports.run = function (bill, log) {
  'use strict'
  log.log('x', { bill })
  return shop.pay(bill, 1, 2)
}
exports.gen = function * (bill) { yield bill.cents }
if (true) { const f = ({ bill }, [first]) => { return bill.cents + first.total }; exports.f = f }
