type Base = Readonly<{ id: string; total: number }>
export type Order = Base & { note?: string }
export type Live<T extends Base> = T & { live: true }
export async function loadOrders(): Promise<Live<Order>[]> { return [] }
