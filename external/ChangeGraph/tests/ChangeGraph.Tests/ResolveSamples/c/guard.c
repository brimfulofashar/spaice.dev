typedef struct GuardBytes
{
    int size;
} Guard;

int guarded(Guard *guard)
{
    return guard[1].size; // => Guard.size
}
