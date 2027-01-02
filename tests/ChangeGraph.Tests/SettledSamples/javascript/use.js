const fs = require('fs')
const express = require('express')
const { EventEmitter } = require('events')
const { Order, Ticket, Bill, Failed } = require('./shop')

const both = () => [new Order(), new Ticket()]
const held = () => ({ order: new Order(), slip: new Ticket() })

// only the code around them calls these
function inside() {
  const settle = async (bill, again) => {
    if (again) await settle(bill, false)
    return bill.order.refund() // => Bill.order, Order.refund
  }
  settle(new Bill(), true)
  function pay(bill) { return bill.order.refund() } // => Bill.order, Order.refund
  pay(new Bill())
}
inside() // => inside

function apart() {
  const [order, ticket] = both() // => both
  order.refund() // => Order.refund
  ticket.tear() // => Ticket.tear
  const { slip, order: first } = held() // => held, held.order, held.slip
  slip.tear() // => Ticket.tear
  first.refund() // => Order.refund
  const { order: { total: found } } = new Bill() // => Bill.order, Order.total
  console.log(found)
  for (const [key, value] of Object.entries({ a: new Bill() })) value.order.refund() // => Bill.order, Order.refund
  const all = new Map([['a', new Bill()]])
  for (const [kind, text] of all) text.order.refund() // => Bill.order, Order.refund
  all.forEach((value, key) => value.order.refund()) // => Bill.order, Order.refund
}

function lambdas() {
  const bills = [new Bill()]
  bills.map(b => b.order)[0].refund() // => Bill.order, Order.refund
  bills.map(b => [b.order, b.cents]).forEach(([shown, second]) => shown.refund()) // => Bill.cents, Bill.order, Order.refund
  bills.map(b => ({ label: b.order })).forEach(({ label }) => label.refund()) // => Bill.order, Order.refund
  bills.reduce((sum, b) => sum + b.cents, 0) // => Bill.cents
  bills.sort((a, b) => a.cents - b.cents)[0].order.refund() // => Bill.cents, Bill.order, Order.refund
  bills.find(b => b.cents > 1)?.order.refund() // => Bill.cents, Bill.order, Order.refund
  const { first, ...rest } = { first: 1, text: 2 }
  console.log(first, rest)
}

async function library() {
  const app = express()
  app.get('/', (req, res) => {
    console.log(req, res)
  })
  const answer = await fetch('/a')
  const data = await answer.json()
  console.log(answer.headers, data)
  const bus = new EventEmitter()
  bus.emit('told')
  try {
    apart() // => apart
  } catch (e) {
    console.log(e)
    if (e instanceof Failed) e.order.refund() // => Failed.order, Order.refund
  }
  return told(1)

  function told(ready) {
    return ready
  }
}

// every call gives it a bill
function settle(bill) {
  return bill.order.refund() // => Bill.order, Order.refund
}

const PAID = Symbol('paid')

class Till {
  #bill = new Bill()
  #list

  open() {
    this.#list = [this.#bill] // => Till.#list, Till.#bill
    settle(this.#bill) // => settle, Till.#bill
    return this.#close() // => Till.#close
  }

  #close() {
    return this.#list // => Till.#list
  }

  [PAID](first, done) { // => PAID
    done(first, this.#bill.cents) // => Till.#bill, Bill.cents
  }
}

const Timed = Base => class extends Base {
  tick() {
    return this.when.cents // => Timed.when, Bill.cents
  }

  start() {
    this.when = new Bill()
  }
}

class Clock extends Timed(Till) {
  ring() {
    this.open() // => Till.open
    return this.tick() // => Timed.tick
  }
}

exports.first = exports.label = void 0
exports.first = new Clock()
module.exports = { lambdas, library }
