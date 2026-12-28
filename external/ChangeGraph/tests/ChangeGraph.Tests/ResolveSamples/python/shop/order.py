from typing import Generic, Optional, TypeVar

T = TypeVar("T")


class Store:
    def stash(self, order):
        return order


class Order:
    def __init__(self, store: Store, total=0):
        self.store = store
        self.total = total
        self.ticket = Ticket()

    def refund(self) -> "Order":
        return self.store.stash(self)  # => Order.store, Store.stash

    def duplicate(self):
        return Order(self.store)  # => Order.store


class RushOrder(Order):
    pass


class Ticket:
    def refund(self):
        pass

    def cancel(self):
        pass


class Repository(Generic[T]):
    def load(self, id) -> Optional[T]:
        pass
