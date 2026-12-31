import { useRouter } from 'next/navigation'
import Total, { Box, Card, Row, Tabs } from '@/components/card'
import { loadOrders } from '@/lib/order'

export default async function Orders() {
  const orders = await loadOrders() // => loadOrders
  const router = useRouter()
  return (
    <Box wide className="list"> {/* => Box, BoxProps.wide */}
      <Total orders={orders} /> {/* => Total.orders */}
      {orders.map(order => (
        <Card key={order.id} order={order} onPick={o => router.push(`/orders/${o.id}`)}> {/* => Card, CardProps.onPick, CardProps.order, Base.id, page.tsx */}
          {order.live ? <Row order={order} /> : <i title="none">none</i> /* => Live.live, Row, Row.order */}
        </Card>
      ))}
      <Tabs.List order={orders[0]} /> {/* => Tabs, Tabs.List */}
    </Box>
  )
}
