import 'dart:async';
import 'dart:io';

import 'package:http/http.dart' as http;

import 'shop.dart';

class Use {
  (Order, Ticket) pair() => throw 1;
  ({Order order, Ticket slip}) both() => throw 1;

  void apart(Bill bill, Map<String, Bill> all, List<(Order, Ticket)> pairs) {
    pair().$2.tear(); // => Use.pair, Ticket.tear
    both().slip.tear(); // => Use.both, Ticket.tear
    final (order, ticket) = pair(); // => Use.pair
    order.refund(); // => Order.refund
    ticket.tear(); // => Ticket.tear
    final (order: held, slip: text) = both(); // => Use.both
    text.tear(); // => Ticket.tear
    for (final (first, second) in pairs) second.tear(); // => Ticket.tear
    for (final entry in all.entries) entry.value.order.refund(); // => Bill.order, Order.refund
    for (final MapEntry(:key, :value) in all.entries) value.order.refund(); // => Bill.order, Order.refund
    all.forEach((key, value) => value.order.refund()); // => Bill.order, Order.refund
    all['a']?.order.refund(); // => Bill.order, Order.refund
  }

  Order match(Step step, Object boxed) {
    switch (step) {
      case Paid(bill: Bill(order: final found, cents: > 1)): // => Bill.cents, Bill.order, Paid.bill
        found.refund(); // => Order.refund
      case Paid(:final bill): // => Paid.bill
        bill.order.refund(); // => Bill.order, Order.refund
      case Sent shown:
        shown.to.tear(); // => Sent.to, Ticket.tear
    }
    if (boxed case Ticket label) label.tear(); // => Ticket.tear
    if (boxed is Bill && boxed.cents > 1) boxed.order.refund(); // => Bill.cents, Bill.order, Order.refund
    return switch (step) {
      Paid(bill: var kind) => kind.order.refund(), // => Bill.order, Order.refund, Paid.bill
      _ => Order(),
    };
  }

  void lambdas(List<Bill> bills, Bill Function() asked, Order Function(Bill) told, void Function(Order Function(Bill)) pick) {
    asked().order.refund(); // => Bill.order, Order.refund
    told(asked()).refund(); // => Order.refund
    pick((b) => b.order.refund()); // => Bill.order, Order.refund
    bills.map((b) => b.order).first.refund(); // => Bill.order, Order.refund
    bills.map((b) => (b.order, b.cents)).first.$1.refund(); // => Bill.cents, Bill.order, Order.refund
    bills.fold(0, (sum, b) => sum + b.cents); // => Bill.cents
    bills.sort((a, b) => a.cents - b.cents); // => Bill.cents
    bills.expand((b) => [b.order]).first.refund(); // => Bill.order, Order.refund
    final void Function(Bill) telling = (b) => b.order.refund(); // => Bill.order, Order.refund
  }

  Future<void> library(File file) async {
    print(file.path);
    final answer = await http.get(Uri.parse('a'));
    print(answer.statusCode);
    final heard = Stream.value(1).listen((n) => print(n));
    heard.cancel();
    try {
      pair(); // => Use.pair
    } on Failed catch (e) {
      e.order.refund(); // => Failed.order, Order.refund
    } on HttpException catch (e) {
      print(e.message);
    }
    int told(int ready) => ready;
    told(1);
  }
}
