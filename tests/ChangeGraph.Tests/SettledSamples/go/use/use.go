package use

import (
	"context"
	"database/sql"
	"errors"
	"net/http"
	"sort"

	"example.com/shop"
	"github.com/spf13/pflag"
)

type pair struct {
	bill   *shop.Bill
	ticket *shop.Ticket
}

func apart(all map[string]*shop.Bill, pairs []pair, asked func() *shop.Bill, told func(*shop.Bill) *shop.Order) {
	order, ticket, err := shop.Both() // => Both
	order.Refund() // => Order.Refund
	ticket.Tear() // => Ticket.Tear
	asked().Order.Refund() // => Bill.Order, Order.Refund
	told(asked()).Refund() // => Order.Refund
	for Key, Value := range all {
		Value.Order.Refund() // => Bill.Order, Order.Refund
		_ = Key
	}
	for _, p := range pairs {
		p.ticket.Tear() // => pair.ticket, Ticket.Tear
	}
	if Found, ok := all["a"]; ok {
		Found.Order.Refund() // => Bill.Order, Order.Refund
	}
	for _, c := range []struct {
		Text string
		Want *shop.Bill
	}{{Text: "a", Want: nil}} {
		c.Want.Order.Refund() // => Bill.Order, Order.Refund
		_ = c.Text
	}
	shop.Each(nil, func(n int, b *shop.Bill) bool { return b.Cents > n }) // => Each, Bill.Cents
	sort.Slice(pairs, func(i, j int) bool { return pairs[i].bill.Cents < pairs[j].bill.Cents }) // => Bill.Cents, pair.bill
	var failed *shop.Failed
	if errors.As(err, &failed) {
		failed.Order.Refund() // => Failed.Order, Order.Refund
	}
	ch := make(chan *shop.Bill)
	(<-ch).Order.Refund() // => Bill.Order, Order.Refund
	for b := range ch {
		b.Order.Refund() // => Bill.Order, Order.Refund
	}
	Told := func(Ready int) int { return Ready }
	Told(1)
}

func match(step shop.Step, boxed any) {
	switch s := step.(type) {
	case *shop.Paid:
		s.Bill.Order.Refund() // => Bill.Order, Order.Refund, Paid.Bill
	}
	if Shown, ok := boxed.(*shop.Ticket); ok {
		Shown.Tear() // => Ticket.Tear
	}
}

func library(w http.ResponseWriter, r *http.Request, db *sql.DB) {
	ctx, Cancel := context.WithCancel(r.Context())
	defer Cancel()
	_ = r.Method + r.Host + r.URL.Host
	_ = r.Body.Close()
	rows, err := db.QueryContext(ctx, "select 1")
	_ = rows.Scan(nil)
	_ = errors.Unwrap(err)
	flags := pflag.NewFlagSet("a", 1)
	_ = flags.Lookup("a").Value
	answer, _ := http.Get("a")
	_ = answer.Status
}
