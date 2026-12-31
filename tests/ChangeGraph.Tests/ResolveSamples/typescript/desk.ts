import Ticket, { Order as Purchase, Store, type Repository, Book } from './order'
import * as orders from './order'

export const makeOrder = (): Purchase => new Purchase(new Store())

export async function run(everything: Purchase[], ticket: Ticket, book: Repository<Purchase>, other: Book) {
  const a = new Purchase(new Store())
  a.refund() // => Order.refund
  makeOrder().refund() // => makeOrder, Order.refund
  a.duplicate().refund() // => Order.duplicate, Order.refund
  ticket.refund() // => Ticket.refund
  for (const o of everything) o.refund() // => Order.refund
  everything.map(o => o.duplicate()).forEach(o => o.refund()) // => Order.duplicate, Order.refund
  console.log(`total ${a.total}`) // => Order.total
  book.load(1).refund() // => Repository.load, Order.refund
  other.load(1).refund() // => Repository.load, Order.refund
  const list = await book.everything() // => Repository.everything
  list[0].refund() // => Order.refund
  new orders.Order(new Store()).refund() // => Order.refund
  const { total } = a // => Order.total
  const refund = 1
  console.log(refund) // => none
}
