<?php

namespace Shop\Shop;

class Order
{
    public int $total = 0;

    public function refund(): static { return $this; }
}

class Ticket
{
    public function tear(): void {}
}

class Bill
{
    public function __construct(public Order $order, public int $cents, public ?Bill $after = null) {}
}

class Failed extends \RuntimeException
{
    public function __construct(public readonly Order $order) { parent::__construct('failed'); }
}

enum State: string
{
    case Open = 'open';
    case Paid = 'paid';
}
