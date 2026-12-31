<?php

namespace Shop\Orders;

class Store
{
    public function stash(Order $order): Order
    {
        return $order;
    }
}

class Ticket
{
    public function refund(): void
    {
    }

    public function cancel(): void
    {
    }
}

class RushOrder extends Order
{
}
