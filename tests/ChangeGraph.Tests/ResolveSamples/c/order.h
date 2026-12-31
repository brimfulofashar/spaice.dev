#ifndef ORDER_H
#define ORDER_H

struct store {
    int size;
};

typedef struct order {
    struct store *store;
    int total;
} Order;

enum state { OPEN_STATE, PAID_STATE };

Order *order_open(int total);

int order_refund(Order *order);

#endif
