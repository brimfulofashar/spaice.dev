<?php
namespace Shop;

class Kinds
{
    const PAID = 1;

    public function make()
    {
        return new class($this->size()) { // => Kinds.size
            private $count;

            public function count() { return $this->count; }
        };
    }

    public function size() { return self::PAID; } // => Kinds.PAID
}
