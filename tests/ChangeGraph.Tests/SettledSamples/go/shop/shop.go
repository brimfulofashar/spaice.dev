package shop

type Order struct{ Total int }

func (o *Order) Refund() *Order { return o }

type Ticket struct{}

func (t *Ticket) Tear() {}

type Bill struct {
	Order *Order
	Cents int
	After *Bill
}

type Step interface{ Done() bool }

type Paid struct{ Bill *Bill }

func (p *Paid) Done() bool { return true }

type Failed struct{ Order *Order }

func (f *Failed) Error() string { return "failed" }

func Both() (*Order, *Ticket, error) { return nil, nil, nil }

func Each(bills []*Bill, each func(n int, b *Bill) bool) {}
