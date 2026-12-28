#include <stdio.h>
#include "order.h"

int run(Order *orders, int n)
{
    Order *a = order_open(1); // => order_open
    printf("%d", a->total); // => Order.total
    order_refund(a); // => order_refund
    a->store->size = 2; // => Order.store, store.size
    enum state s = PAID_STATE; // => state.PAID_STATE
    int order_refund = 1;
    return order_refund; // => none
}
