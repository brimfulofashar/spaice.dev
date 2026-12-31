// Package shop handles orders.
package shop

import (
	"errors"
	"fmt"
)

const MaxItems = 100

const (
	StatusOpen = iota
	StatusPaid
)

var (
	ErrEmpty = errors.New("empty { order")
	debug    = false
)

// Order is a customer order.
type Order struct {
	ID    string `json:"id"`
	Items []Item
	*Base
	total, count int
}

type Store interface {
	Get(id string) (*Order, error)
	fmt.Stringer
}

type ID = string

type (
	Price float64
	Hook  func(o *Order) error
)

// NewOrder creates an order.
func NewOrder(id string) *Order {
	return &Order{
		ID: id,
	}
}

func (o *Order) Total() float64 {
	sum := 0.0
	for _, it := range o.Items {
		sum += it.Price
	}
	return sum
}

func Map[T any, R any](xs []T, f func(T) R) []R {
	out := make([]R, 0, len(xs))
	return out
}

var registry = map[string]Store{
	"default": nil,
}
