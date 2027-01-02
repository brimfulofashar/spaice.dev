import express, { type Request, type Response } from 'express'
import { z } from 'zod'
import { Order, Ticket, Failed, type Bill, type Step } from './shop'

const both = (): [Order, Ticket] => [new Order(), new Ticket()]
const named = (): [one: Order, other: Ticket] => both() // => both
const made = () => ({ held: new Order(), slip: new Ticket() })

function apart(bill: Bill, all: Map<string, Bill>, by: Record<string, Bill>, pairs: [Order, Ticket][]) {
  const [order, ticket] = both() // => both
  order.refund() // => Order.refund
  ticket.tear() // => Ticket.tear
  named()[1].tear() // => named, Ticket.tear
  made().slip.tear() // => made, made.slip, Ticket.tear
  const { held, slip: text } = made() // => made, made.held, made.slip
  held.refund() // => Order.refund
  text.tear() // => Ticket.tear
  const { order: { total: found }, after } = bill // => Bill.after, Bill.order, Order.total
  after?.order.refund() // => Bill.order, Order.refund
  console.log(found)
  for (const [first, second] of pairs) second.tear() // => Ticket.tear
  for (const [key, value] of all) value.order.refund() // => Bill.order, Order.refund
  for (const [key, value] of Object.entries(by)) value.order.refund() // => Bill.order, Order.refund
  for (const shown of all.values()) shown.order.refund() // => Bill.order, Order.refund
  all.get('a')?.order.refund() // => Bill.order, Order.refund
}

function step(s: Step) {
  switch (s.kind) { // => Paid.kind, Sent.kind
    case 'paid': return s.bill.order.refund() // => Bill.order, Order.refund, Paid.bill
    case 'sent': return s.to.tear() // => Sent.to, Ticket.tear
  }
}

function lambdas(bills: Bill[], told: (bill: Bill) => void, asked: () => Bill, pick: (each: (b: Bill) => Order) => void) {
  asked().order.refund() // => Bill.order, Order.refund
  pick(x => x.order.refund()) // => Bill.order, Order.refund
  bills.map(b => b.order)[0].refund() // => Bill.order, Order.refund
  bills.map(b => [b.order, b.cents] as const).forEach(([shown, second]) => shown.refund()) // => Bill.cents, Bill.order, Order.refund
  bills.map(b => ({ label: b.order })).forEach(({ label }) => label.refund()) // => Bill.order, Order.refund
  bills.reduce((sum, b) => sum + b.cents, 0) // => Bill.cents
  bills.flatMap(b => [b.order]).find(o => o.total > 1)?.refund() // => Bill.order, Order.refund, Order.total
  const each: (b: Bill) => Order = b => b.order // => Bill.order
  Promise.all(bills.map(async b => b.order)).then(all => all[0].refund()) // => Bill.order, Order.refund
  return (b: Bill) => told(b)
}

const telling: (b: Bill) => void = b => b.order.refund() // => Bill.order, Order.refund

async function library(req: Request, res: Response) {
  const app = express()
  app.get('/', (ask, answer) => { console.log(ask, answer) })
  app.listen(1)
  res.status(200).send(req.body.shown)
  const shape = z.object({ text: z.string() })
  console.log(shape.parse({}).text)
  const answer = await fetch('/a')
  console.log(answer.headers, await answer.json())
  try {
    both() // => both
  } catch (e) {
    if (e instanceof Failed) console.log(e.order.refund(), e.cause) // => Failed.order, Order.refund
  }
  return told(1)

  function told(ready: number) { return ready }
}
