import shop from './shop.js'
export function typed(bill: any, n?: number): number { return bill.cents + (n ?? 0) }
export const arrow = (bill: any): number => bill.cents
