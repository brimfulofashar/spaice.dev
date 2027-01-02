using static Shop.Orders.Help;

namespace Shop.Orders;

public record Bill(Order Order, int Cents, Bill? After = null);

public abstract record Step;
public record Paid(Bill Bill) : Step;
public record Sent(string To, int Days) : Step;

public static class Help
{
    public static Bill Billed(Order order) => new(order, 1);
}

public class Apart
{
    private readonly List<(Bill Bill, Ticket Ticket)> _pairs = [];

    private static (Order Order, Ticket Slip) Both() => default;

    public void Run(Step step, Bill bill, Dictionary<string, Bill> all, Action<Bill> told, Func<Bill> asked)
    {
        Both().Order.Refund(); // => Apart.Both, Order.Refund
        Both().Slip.Cancel(); // => Apart.Both, Ticket.Cancel
        var (order, slip) = Both(); // => Apart.Both
        order.Refund(); // => Order.Refund
        slip.Cancel(); // => Ticket.Cancel
        foreach (var (one, ticket) in _pairs) ticket.Cancel(); // => Apart._pairs, Ticket.Cancel
        foreach (var pair in _pairs) pair.Bill.Order.Refund(); // => Apart._pairs, Bill.Order, Order.Refund
        _pairs.Select(p => (Of: p.Ticket, 1)).First().Of.Cancel(); // => Apart._pairs, Ticket.Cancel
        var (held, cents, after) = bill;
        held.Refund(); // => Order.Refund
        if (bill is { After: { Order: var old, Cents: > 3 } }) old.Refund(); // => Bill.After, Bill.Cents, Bill.Order, Order.Refund
        if (bill is { After.Order.Total: > 0 and < 9 or 12 }) return; // => Bill.After, Bill.Order, Order.Total
        if (step is Paid { Bill: var due } && due.Cents > 1) return; // => Bill.Cents, Paid.Bill
        if (step is not Sent { Days: > 2 } late) return; // => Sent.Days
        late.To.Trim(); // => Sent.To
        switch (step)
        {
            case Paid(var b) when b.Cents > 2: // => Bill.Cents
                b.Order.Refund(); // => Bill.Order, Order.Refund
                break;
            case Sent s:
                s.To.Trim(); // => Sent.To
                break;
        }
        var made = step switch { Paid p => p.Bill, _ => bill }; // => Paid.Bill
        made.Order.Refund(); // => Bill.Order, Order.Refund
        Billed(held).Order.Refund(); // => Help.Billed, Bill.Order, Order.Refund
        told(bill);
        asked().Order.Refund(); // => Bill.Order, Order.Refund
        Bill next = new(held, 2) { After = bill }; // => Bill.After
        all.GetValueOrDefault("a")?.Order.Refund(); // => Bill.Order, Order.Refund
        all.Values.OrderBy(x => x.Cents).ToList().ForEach(x => x.Order.Refund()); // => Bill.Cents, Bill.Order, Order.Refund
        all.Values.GroupBy(x => x.Order.Total).ToDictionary(g => g.Key, g => g.First().Cents); // => Bill.Cents, Bill.Order, Order.Total
        all.Values.Zip(_pairs).First().Second.Ticket.Cancel(); // => Apart._pairs, Ticket.Cancel
        all.Values.Aggregate(0, (sum, x) => sum + x.Cents); // => Bill.Cents
        all.Values.Aggregate(slip, (last, x) => { last.Cancel(); x.Order.Refund(); return last; }); // => Bill.Order, Order.Refund, Ticket.Cancel
        Local().Order.Refund(); // => Bill.Order, Order.Refund

        Bill Local() => bill;
    }

    public Action<Bill> Telling() => x => x.Order.Refund(); // => Bill.Order, Order.Refund
}
