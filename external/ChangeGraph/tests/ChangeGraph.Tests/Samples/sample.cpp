#include <vector>
#include <string>

namespace shop {
namespace detail {
int helper(int x);
}

/// A shopping cart.
template <typename T, typename Alloc = std::allocator<T>>
class Cart : public Base {
public:
    Cart();
    explicit Cart(int capacity) : items_(capacity) {}
    ~Cart() override;

    void add(const T& item);
    [[nodiscard]] std::size_t size() const noexcept { return items_.size(); }
    Cart& operator+=(const T& item);

    static constexpr int kMax = 10;

protected:
    struct Line {
        T item;
        int qty = 1;
    };

private:
    std::vector<T, Alloc> items_;
    std::string note_ = R"(raw { string })";
};

enum class Status : int { Open, Paid };

using Price = double;

template <typename T>
void Cart<T>::add(const T& item) {
    items_.push_back(item);
}

extern "C" {
void c_api(int);
}
}  // namespace shop

int main() {
    shop::Cart<int> c;
    return 0;
}
