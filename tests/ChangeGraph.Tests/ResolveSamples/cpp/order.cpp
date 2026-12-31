#include "order.h"

namespace shop {

Order* Store::stash(Order* order) {
    return order;
}

Order* Order::refund() {
    return store->stash(this); // => Order.store, Store.stash
}

}
