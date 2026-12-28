from typing import Generic, TypeVar

T = TypeVar("T")


class Shelf(Generic[T]):
    def put(self, item: T) -> T:  # => T
        return item
