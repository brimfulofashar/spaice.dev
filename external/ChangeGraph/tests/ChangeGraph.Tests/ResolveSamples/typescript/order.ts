export class Store {
  stash(order: Order): Order {
    return order
  }
}

export class Order {
  total = 0

  constructor(private store: Store) {}

  refund(): Order {
    return this.store.stash(this) // => Order.store, Store.stash
  }

  duplicate() {
    return new Order(this.store) // => Order.store
  }
}

export default class Ticket {
  refund(): void {}

  cancel(): void {}
}

export interface Repository<T> {
  load(id: number): T
  everything(): Promise<T[]>
}

export type Book = Repository<Order>
