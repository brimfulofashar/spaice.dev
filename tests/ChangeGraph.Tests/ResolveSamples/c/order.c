#include "order.h"

static int count_of(struct store *store)
{
    return store->size; // => store.size
}

Order *order_open(int total)
{
    return 0;
}

int order_refund(Order *order)
{
    return count_of(order->store); // => count_of, Order.store
}
