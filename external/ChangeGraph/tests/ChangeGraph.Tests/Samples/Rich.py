"""Module docstring with def fake(): and class Fake: inside."""
import os
from typing import List

LIMIT: int = 10
NAMES = [
    "a",
    "b",
]


# helper comment
@staticmethod
@another(
    arg=1,
)
def load(path: str) -> str:
    text = """
def not_a_function():
    pass
"""
    if path:
        return text
    return ""


class Repo(object):
    """Doc."""

    default = {"k": "v"}

    def __init__(self, root):
        self.root = root

    @property
    def size(self):
        def inner():
            return 1
        return inner()

    async def fetch(self, key,
                    default=None):
        return default

    class Nested:
        def ping(self):
            return "pong"


def last():
    return load("x")
