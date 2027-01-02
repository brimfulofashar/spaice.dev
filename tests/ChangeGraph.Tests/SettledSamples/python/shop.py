from dataclasses import dataclass
from enum import Enum
from typing import NamedTuple, Protocol


class State(Enum):
    OPEN = 1
    PAID = 2


@dataclass
class Order:
    total: int
    state: State

    def refund(self) -> "Order":
        return self


@dataclass
class Bill:
    order: Order
    cents: int


class Pair(NamedTuple):
    order: Order
    cents: int


class Ticket:
    def tear(self):
        pass


class Failed(Exception):
    def __init__(self, order: Order):
        self.order = order
