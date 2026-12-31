import React, { forwardRef, memo, type ReactNode } from 'react'
import type { Order } from '@/lib/order'

export type CardProps = { order: Order; big?: boolean; onPick(order: Order): void; children?: ReactNode }

export function Card({ order, big, onPick, children }: CardProps) { // => CardProps.big, CardProps.children, CardProps.onPick, CardProps.order
  return (
    <button className={big ? 'big' : 'small'} onClick={() => onPick(order)}>
      {order.id /* => Base.id */}
      It's {order.total} {children}
    </button>
  )
}

export const Price = ({ value, sign = '$' }: { value: number; sign?: string }) => <b>{sign}{value}</b>

export const Row = memo(function Row(props: { order: Order }) {
  return <Price value={props.order.total} /> // => Base.total, Price, Price.value
})

interface BoxProps extends React.HTMLAttributes<HTMLDivElement> { wide?: boolean }
export const Box = forwardRef<HTMLDivElement, BoxProps>(({ wide, className, ...rest }, ref) => <div ref={ref} {...rest} />)

export default class Total extends React.Component<{ orders: Order[] }, { open: boolean }> {
  render() {
    return <Price value={this.props.orders.length} /> // => Price, Price.value, Total.orders
  }
}

export const Tabs = { List: Row, Panel: Box }
