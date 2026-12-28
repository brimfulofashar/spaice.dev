package billing

import (
	"fmt"

	"example.com/shop/orders"
)

type Desk struct {
	book *orders.Repository[*orders.Order]
}

func MakeOrder() *orders.Order {
	return &orders.Order{}
}

func (d *Desk) Run(all []*orders.Order, ticket orders.Ticket, boxed any) {
	a := &orders.Order{}
	a.Refund() // => Order.Refund
	MakeOrder().Refund() // => MakeOrder, Order.Refund
	a.Duplicate().Refund() // => Order.Duplicate, Order.Refund
	a.Store.Stash(a) // => Order.Store, Store.Stash
	ticket.Refund() // => Ticket.Refund
	for _, o := range all {
		o.Refund() // => Order.Refund
	}
	b, err := a.Refund() // => Order.Refund
	b.Duplicate() // => Order.Duplicate
	all[0].Refund() // => Order.Refund
	d.book.Load(1).Refund() // => Desk.book, Repository.Load, Order.Refund
	r := orders.RushOrder{}
	r.Duplicate() // => Order.Duplicate
	boxed.(orders.Ticket).Cancel() // => Ticket.Cancel
	Refund := 1
	fmt.Println(Refund, err) // => none
}
