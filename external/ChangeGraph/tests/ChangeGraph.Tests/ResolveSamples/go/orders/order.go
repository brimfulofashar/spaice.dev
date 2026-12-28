package orders

type Store struct {
	name string
}

func (s *Store) Stash(o *Order) *Order {
	return o
}

type Order struct {
	Store *Store
	Total int
}

func (o *Order) Refund() (*Order, error) {
	return o.Store.Stash(o), nil // => Order.Store, Store.Stash
}

func (o *Order) Duplicate() *Order {
	return &Order{Total: o.Total} // => Order.Total
}

type RushOrder struct {
	Order
}

type Ticket struct{}

func (t Ticket) Refund() {}

func (t Ticket) Cancel() {}

type Repository[T any] struct{}

func (r *Repository[T]) Load(id int) T {
	var zero T
	return zero
}
