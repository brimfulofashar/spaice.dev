import 'dart:math';

const version = '1.0';

/// An order.
@immutable
class Order extends Base with Logging implements Comparable<Order> {
  final List<Item> items;
  static int count = 0;
  String? _note = "x { not a block";

  Order(this.items) : super();

  Order.empty() : this(const []);

  factory Order.fromJson(Map<String, dynamic> json) {
    return Order(json['items']);
  }

  double get total => items.fold(0, (s, i) => s + i.price);

  set note(String v) => _note = v;

  @override
  int compareTo(Order other) => total.compareTo(other.total);

  Future<void> save() async {
    final raw = r'C:\path { raw }';
  }
}

mixin Logging {
  void log(String m) => print(m);
}

extension OrderX on Order {
  bool get isEmpty => items.isEmpty;
}

enum Status { open, paid }

typedef Handler = void Function(Order);

int helper(int x) {
  return x * 2;
}

final registry = <String, Order>{};
