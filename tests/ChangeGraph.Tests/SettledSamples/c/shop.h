struct order { int total; };
struct bill {
    struct order *order;
    int cents;
    struct bill *after;
    union { int whole; struct { int high, low; } part; } sum;
    int (*pay)(struct bill *bill);
};
struct bill *bill_open(struct order *order);
typedef struct bill *(*opener)(struct order *order);
