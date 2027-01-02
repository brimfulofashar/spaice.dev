#pragma once
#include <stdexcept>
#include <variant>
#include <vector>

namespace shop {

struct Order {
    int total;
    Order& refund();
};

struct Ticket {
    void tear();
};

struct Bill {
    Order order;
    int cents;
    std::vector<Bill> after;
};

struct Failed : std::runtime_error {
    Order order;
};

}
