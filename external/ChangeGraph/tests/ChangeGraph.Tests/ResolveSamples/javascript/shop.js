const { kStock } = require('./keys')
const totals = require('./totals')
const { Ticket } = require('./order')

/**
 * @typedef {object} Basket
 * @property {Ticket} ticket
 */

class Query {
  where(name) {
    return this
  }
}

class PriceQuery extends Query {
  cheapest() {}
}

function Shelf() {
  this[kStock] = []
}

Shelf.prototype.take = function () {
  return this[kStock] // => keys.kStock
}

Shelf.prototype.sealed = true

Object.defineProperty(Shelf.prototype, 'labels', { get() { return [] } })

/** @param {Basket} basket */
function open(basket) {
  basket.ticket.cancel() // => Basket.ticket, Ticket.cancel
  new PriceQuery().where('a').cheapest() // => Query.where, PriceQuery.cheapest
  totals([1]) // => totals
  const shelf = new Shelf() // => Shelf
  if (shelf.sealed) shelf.labels.sort() // => Shelf.sealed, Shelf.labels
  const waiting = []
  waiting.push(new Ticket())
  waiting[0].cancel() // => Ticket.cancel
}

module.exports = open
