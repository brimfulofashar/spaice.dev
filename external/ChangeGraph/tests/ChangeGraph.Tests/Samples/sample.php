<?php

declare(strict_types=1);

namespace App\Billing;

use App\Models\Order;

const VERSION = "1.0";

/**
 * Invoices for orders.
 */
#[Entity]
final class Invoice extends Document implements \JsonSerializable
{
    public const TAX = 0.2;
    private static int $count = 0;
    protected ?Order $order = null;

    public function __construct(private readonly string $number)
    {
        self::$count++;
    }

    public function total(): float
    {
        $sql = <<<SQL
            SELECT { not a block } FROM t
            SQL;
        return $this->order?->amount * (1 + self::TAX);
    }

    abstract protected function render(array $opts = []): string;

    public static function make(string $n): static { return new static($n); }
}

interface Payable
{
    public function pay(float $amount): bool;
}

trait Logs
{
    protected function log(string $msg): void
    {
        echo "# not a comment {";
    }
}

enum Status: string
{
    case Open = 'open';
    case Paid = 'paid';
}

function helper(int $x): int
{
    return $x * 2;
}
