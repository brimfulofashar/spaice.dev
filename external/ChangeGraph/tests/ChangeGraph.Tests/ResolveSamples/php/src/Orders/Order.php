<?php

namespace Shop\Orders;

class Order
{
    public int $total = 0;

    public function __construct(private Store $store)
    {
    }

    public function refund(): Order
    {
        return $this->store->stash($this); // => Order.store, Store.stash
    }

    public function duplicate()
    {
        return new Order($this->store); // => Order.store
    }

    public static function make(): static
    {
        return new static(new Store());
    }
}
