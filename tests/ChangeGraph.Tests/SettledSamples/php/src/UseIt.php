<?php

namespace Shop;

use Shop\Shop\{Bill, Failed, Order, State, Ticket};

class UseIt
{
    /** @return array{Order, Ticket} */
    private function both(): array { return [new Order(), new Ticket()]; }

    /** @return array{order: Order, slip: Ticket} */
    private function held(): array { return ['order' => new Order(), 'slip' => new Ticket()]; }

    /**
     * @param array<string, Bill> $all
     * @param list<array{Order, Ticket}> $pairs
     */
    public function apart(array $all, array $pairs): void
    {
        [$order, $ticket] = $this->both(); // => UseIt.both
        $order->refund(); // => Order.refund
        $ticket->tear(); // => Ticket.tear
        ['slip' => $slip] = $this->held(); // => UseIt.held
        $slip->tear(); // => Ticket.tear
        $this->both()[1]->tear(); // => UseIt.both, Ticket.tear
        $this->held()['slip']->tear(); // => UseIt.held, Ticket.tear
        foreach ($all as $key => $value) $value->order->refund(); // => Bill.order, Order.refund
        foreach ($pairs as [$first, $second]) $second->tear(); // => Ticket.tear
        if (($found = $all['a'] ?? null) !== null) $found->order->refund(); // => Bill.order, Order.refund
    }

    /**
     * @param Bill[] $bills
     * @param callable(): Bill $asked
     * @param \Closure(Bill): Order $told
     */
    public function lambdas(array $bills, callable $asked, \Closure $told): void
    {
        $asked()->order->refund(); // => Bill.order, Order.refund
        $told($asked())->refund(); // => Order.refund
        array_map(fn($b) => $b->order, $bills)[0]->refund(); // => Bill.order, Order.refund
        array_filter($bills, fn($b) => $b->cents > 1)[0]->order->refund(); // => Bill.cents, Bill.order, Order.refund
        array_reduce($bills, fn($sum, $b) => $sum + $b->cents, 0); // => Bill.cents
        usort($bills, fn($a, $b) => $a->cents <=> $b->cents); // => Bill.cents
        array_walk($bills, function ($b) { $b->order->refund(); }); // => Bill.order, Order.refund
        $bills[0]?->after?->order->refund(); // => Bill.after, Bill.order, Order.refund
    }

    public function library(\PDO $db, \DateTimeInterface $day, mixed $boxed): string
    {
        $asked = $db->prepare('select 1');
        $asked->execute();
        $row = $asked->fetch();
        $row = (new \DOMDocument())->getElementById('a')->getAttribute('b');
        try {
            $this->both(); // => UseIt.both
        } catch (Failed $e) {
            $e->order->refund(); // => Failed.order, Order.refund
            echo $e->getMessage();
        } catch (\LogicException | \TypeError $e) {
            echo $e->getMessage();
        }
        $told = fn(int $ready) => $ready;
        $told(1);
        match (true) {
            $boxed instanceof Ticket => $boxed->tear(), // => Ticket.tear
            $boxed instanceof Bill => $boxed->order->refund(), // => Bill.order, Order.refund
        };
        return $day->format('Y') . State::Paid->value . State::from('open')->name; // => State.Paid
    }
}
