#include <algorithm>
#include <filesystem>
#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <numeric>
#include <optional>
#include <sstream>
#include <tuple>
#include "shop.h"

using namespace shop;

std::pair<Order, Ticket> both();
std::tuple<Order, Ticket, int> three();

void apart(std::map<std::string, Bill>& all, std::vector<std::pair<Order, Ticket>>& pairs, Bill bill) {
    both().second.tear(); // => both, Ticket.tear
    auto [order, ticket] = both(); // => both
    order.refund(); // => Order.refund
    ticket.tear(); // => Ticket.tear
    std::get<1>(three()).tear(); // => three, Ticket.tear
    auto [one, two, n] = three(); // => three
    two.tear(); // => Ticket.tear
    for (auto& [key, value] : all) value.order.refund(); // => Bill.order, Order.refund
    for (const auto& [first, second] : pairs) first.refund(); // => Order.refund
    for (auto& entry : all) entry.second.order.refund(); // => Bill.order, Order.refund
    if (auto found = all.find("a"); found != all.end()) found->second.order.refund(); // => Bill.order, Order.refund
    auto [held, cents, after] = bill;
    held.refund(); // => Order.refund
    all.at("a").order.refund(); // => Bill.order, Order.refund
}

void lambdas(std::vector<Bill>& bills, std::function<Bill()> asked, const std::function<Order(const Bill&)>& told) {
    asked().order.refund(); // => Bill.order, Order.refund
    told(asked()).refund(); // => Order.refund
    std::sort(bills.begin(), bills.end(), [](const Bill& a, const Bill& b) { return a.cents < b.cents; }); // => Bill.cents
    std::for_each(bills.begin(), bills.end(), [](auto& b) { b.order.refund(); }); // => Bill.order, Order.refund
    std::find_if(bills.begin(), bills.end(), [&](const auto& b) { return b.cents > 1; })->order.refund(); // => Bill.cents, Bill.order, Order.refund
    std::accumulate(bills.begin(), bills.end(), 0, [](int sum, const Bill& b) { return sum + b.cents; }); // => Bill.cents
    bills.front().after.back().order.refund(); // => Bill.after, Bill.order, Order.refund
    auto pick = [](const Bill& b) { return b.order; }; // => Bill.order
    pick(asked()).refund(); // => Order.refund
    std::optional<Bill> shown = asked();
    shown->order.refund(); // => Bill.order, Order.refund
    shown.value().order.refund(); // => Bill.order, Order.refund
}

void library(std::filesystem::path path, std::weak_ptr<Bill> weak, std::mutex& gate) {
    gate.lock();
    std::ostringstream out;
    out << path.filename() << out.str();
    if (auto text = weak.lock()) text->order.refund(); // => Bill.order, Order.refund
    try {
        both(); // => both
    } catch (const Failed& e) {
        out << e.what() << e.order.total; // => Failed.order, Order.total
    } catch (const std::exception& e) {
        out << e.what();
    }
    auto told = [](int ready) { return ready; };
    told(1);
}
