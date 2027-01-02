export class Order {
  total = 0
  refund(): Order { return this }
}

export class Ticket {
  tear(): void {}
}

export interface Bill { order: Order; cents: number; after?: Bill }

export type Paid = { kind: 'paid'; bill: Bill }
export type Sent = { kind: 'sent'; to: Ticket }
export type Step = Paid | Sent

export class Failed extends Error {
  constructor(readonly order: Order) { super('failed') }
}
