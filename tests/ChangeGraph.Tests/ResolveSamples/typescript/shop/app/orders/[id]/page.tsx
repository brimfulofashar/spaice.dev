import { loadOrders } from '@/lib/order'

export default async function OrderPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params // => none
  const order = (await loadOrders()).find(o => o.id === id) // => Base.id, loadOrders
  return <h1>{order?.note}</h1> // => Order.note
}
