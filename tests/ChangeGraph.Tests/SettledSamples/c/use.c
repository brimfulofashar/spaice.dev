#include <stdlib.h>
#include <sys/stat.h>
#include <time.h>
#include "shop.h"

static int by_cents(const void *a, const void *b)
{
    const struct bill *first = a, *second = b;
    return first->cents - second->cents; /* => bill.cents */
}

int use(struct bill **bills, int n, opener told)
{
    struct bill made = { .order = NULL, .cents = 3 }, *found = &made; /* => bill.cents, bill.order */
    found->order->total = made.sum.part.low; /* => bill.order, bill.sum, bill.sum.part, bill.sum.part.low, order.total */
    told(made.order)->cents++; /* => bill.cents, bill.order */
    found->pay(found); /* => bill.pay */
    qsort(bills, n, sizeof *bills, by_cents); /* => by_cents */
    for (struct bill *shown = bills[0]; shown; shown = shown->after) /* => bill.after */
        shown->order->total++; /* => bill.order, order.total */
    (*bills)->cents = ((struct bill *)malloc(sizeof(struct bill)))->cents; /* => bill.cents */
    time_t now = time(NULL);
    struct stat kind;
    stat("a", &kind);
    return localtime(&now)->tm_year + (int)kind.st_size;
}
