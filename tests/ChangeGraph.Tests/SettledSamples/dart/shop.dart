class Order {
  int total = 0;
  Order refund() => this;
}

class Ticket {
  void tear() {}
}

class Bill {
  final Order order;
  final int cents;
  final Bill? after;
  Bill(this.order, this.cents, [this.after]);
}

sealed class Step {}

class Paid extends Step {
  final Bill bill;
  Paid(this.bill);
}

class Sent extends Step {
  final Ticket to;
  Sent(this.to);
}

class Failed implements Exception {
  final Order order;
  Failed(this.order);
}
