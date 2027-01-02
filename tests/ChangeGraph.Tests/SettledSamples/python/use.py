import re
import sqlite3
from argparse import ArgumentParser
from collections import defaultdict
from functools import reduce
from pathlib import Path
from typing import Callable, Iterable

from shop import Bill, Failed, Order, Pair, State, Ticket


def both() -> tuple[Order, Ticket]:
    return Order(1, State.OPEN), Ticket()  # => State.OPEN


def pairs() -> list[tuple[Order, Ticket]]:
    return [both()]  # => both


def take_apart():
    order, ticket = both()  # => both
    order.refund()  # => Order.refund
    ticket.tear()  # => Ticket.tear
    both()[1].tear()  # => both, Ticket.tear
    for one, other in pairs():  # => pairs
        other.tear()  # => Ticket.tear
    for n, (one, other) in enumerate(pairs()):  # => pairs
        one.refund()  # => Order.refund
    for one, other in zip(pairs(), pairs()):  # => pairs
        one[1].tear()  # => Ticket.tear
    first, *rest = [Order(1, State.OPEN)]  # => State.OPEN
    first.refund()  # => Order.refund


def match_it(step: Bill | Ticket | Pair, bill: Bill):
    match step:
        case Bill(order=Order(total=found), cents=c) if c > 1:  # => Bill.cents, Bill.order, Order.total
            print(found, c)
        case Bill(order=held):  # => Bill.order
            held.refund()  # => Order.refund
        case Ticket() as shown:
            shown.tear()  # => Ticket.tear
        case {"kind": text, **label}:
            print(text, label)
        case [first, *second]:
            print(first, second)
        case _:
            pass


def lambdas(all: dict[str, Bill], told: Callable[[], Bill], bills: Iterable[Bill]):
    told().order.refund()  # => Bill.order, Order.refund
    for key, value in all.items():
        value.order.refund()  # => Bill.order, Order.refund
    for value in all.values():
        value.order.refund()  # => Bill.order, Order.refund
    sorted(bills, key=lambda b: b.cents)[0].order.refund()  # => Bill.cents, Bill.order, Order.refund
    max(bills, key=lambda b: b.order.total).cents  # => Bill.cents, Bill.order, Order.total
    list(map(lambda b: b.order, bills))[0].refund()  # => Bill.order, Order.refund
    next(filter(lambda b: b.cents > 1, bills)).order.refund()  # => Bill.cents, Bill.order, Order.refund
    reduce(lambda total, b: total + b.cents, bills, 0)  # => Bill.cents
    made = {b.cents: b.order for b in bills}  # => Bill.cents, Bill.order
    made[1].refund()  # => Order.refund
    [(b.order, b.cents) for b in bills][0][0].refund()  # => Bill.cents, Bill.order, Order.refund
    if (kind := all.get("a")) is not None:
        kind.order.refund()  # => Bill.order, Order.refund
    found = defaultdict(list)
    found["a"].append(1)


def is_one(step, other, all):
    if isinstance(step, Bill) and step.cents:  # => Bill.cents
        step.order.refund()  # => Bill.order, Order.refund
    elif isinstance(step, Ticket):
        step.tear()  # => Ticket.tear
    if not isinstance(other, Bill):
        return
    other.order.refund()  # => Bill.order, Order.refund


def inside(again):
    def settle(bill, twice=False):
        if twice:
            settle(bill)
        return bill.order  # => Bill.order

    settle(twice=True, bill=Bill()).refund()  # => Order.refund
    pay = lambda bill: bill.order.refund()  # => Bill.order, Order.refund
    pay(Bill())


def library(path: Path):
    parser = ArgumentParser()
    parser.add_argument("--text")
    args = parser.parse_args()
    print(args.text, args.kind)
    print(path.parent.stem, path.name)
    if m := re.match("a", "b"):
        print(m.groups())
    with sqlite3.connect("a") as db:
        db.execute("select 1").fetchall()
        db.commit()
    try:
        both()  # => both
    except Failed as failed:
        failed.order.refund()  # => Failed.order, Order.refund
        print(failed.args)
    except (OSError, ValueError) as e:
        print(e.args)

    def told(ready):
        return ready

    told(1)
    print(State.PAID.name, State.PAID.value)  # => State.PAID
