#include <stdio.h>
#define MAX(a, b) ((a) > (b) ? (a) : (b))
#define SWAP(x, y) do { \
    int t = x; x = y; y = t; \
} while (0)

/* A node in a list. */
struct node {
    int value;
    struct node *next;
};

typedef struct {
    double x, y;
} point_t;

typedef unsigned long ulong;

enum color { RED, GREEN = 5, BLUE };

static const char *names[] = { "a", "b" };
int counter = 0;

int add(int a, int b);

/* Adds two numbers. */
int add(int a, int b)
{
    return a + b;
}

static inline char *dup_str(const char *s) {
    char *p = "{ not a block";
    return p;
}

int main(void) {
    printf("%d\n", MAX(1, 2));
    return 0;
}
