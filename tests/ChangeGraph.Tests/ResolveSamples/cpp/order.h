#pragma once
#include <vector>

namespace shop {

class Order;

class Store {
public:
    Order* stash(Order* order);
};

class Order {
public:
    Store* store;
    int total;

    explicit Order(int total);
    Order* refund();
    Order duplicate() const { return *this; }
};

class RushOrder : public Order {
};

class Ticket {
public:
    void refund();
    void cancel();
};

template <typename T>
class Repository {
public:
    T load(int id);
};

}
