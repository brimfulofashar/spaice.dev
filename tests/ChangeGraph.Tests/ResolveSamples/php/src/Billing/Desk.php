<?php

namespace Shop\Billing;

use Shop\Orders\Order;
use Shop\Orders\{Store, Ticket as Slip};

function make_order(): Order
{
    return new Order(new Store());
}

class Desk
{
    /** @param Order[] $all */
    public function run(array $all, Slip $ticket, $boxed)
    {
        $a = new Order(new Store());
        $a->refund(); // => Order.refund
        make_order()->refund(); // => make_order, Order.refund
        $a->duplicate()->refund(); // => Order.duplicate, Order.refund
        Order::make()->refund(); // => Order.make, Order.refund
        $ticket->refund(); // => Ticket.refund
        foreach ($all as $key => $o) {
            $o->refund(); // => Order.refund
        }
        echo "total $a->total {$a->refund()}"; // => Order.total, Order.refund
        (new \Shop\Orders\RushOrder(new Store()))->refund(); // => Order.refund
        if ($boxed instanceof Slip) $boxed->cancel(); // => Ticket.cancel
        $refund = 1;
        echo $refund; // => none
    }
}
