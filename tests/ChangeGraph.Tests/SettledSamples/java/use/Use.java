package use;

import java.nio.file.Path;
import java.util.*;
import java.util.concurrent.ExecutorService;
import java.util.function.*;
import java.util.stream.Collectors;
import shop.*;

public class Use {
    private final Map<String, Bill> all = new HashMap<>();

    void match(Step step, Object boxed) {
        switch (step) {
            case Paid(Bill(Order found, int c, var text)) when c > 1 -> found.refund(); // => Order.refund
            case Paid(var kind) -> kind.order().refund(); // => Bill.order, Order.refund
            case Sent shown -> shown.to().tear(); // => Sent.to, Ticket.tear
        }
        if (step instanceof Paid(Bill(var first, var second, var after)) && second > 1) first.refund(); // => Order.refund
        if (boxed instanceof Ticket label && label != null) label.tear(); // => Ticket.tear
        if (!(boxed instanceof Bill ready)) return;
        ready.order().refund(); // => Bill.order, Order.refund
        var made = switch (step) { case Paid p -> p.bill(); default -> ready; }; // => Paid.bill
        made.order().refund(); // => Bill.order, Order.refund
    }

    void lambdas(List<Bill> bills, Supplier<Bill> asked, Function<Bill, Order> owed, Consumer<Bill> told) {
        asked.get().order().refund(); // => Bill.order, Order.refund
        owed.apply(bills.get(0)).refund(); // => Order.refund
        told.accept(bills.get(0));
        for (Map.Entry<String, Bill> e : all.entrySet()) e.getValue().order().refund(); // => Bill.order, Order.refund, Use.all
        for (var e : all.entrySet()) e.getValue().order().refund(); // => Bill.order, Order.refund, Use.all
        all.forEach((key, value) -> value.order().refund()); // => Bill.order, Order.refund, Use.all
        all.values().stream().map(b -> b.order()).forEach(o -> o.refund()); // => Bill.order, Order.refund, Use.all
        all.computeIfAbsent("a", key -> bills.get(0)).order().refund(); // => Bill.order, Order.refund, Use.all
        bills.stream().map(Bill::order).findFirst().get().refund(); // => Bill.order, Order.refund
        bills.stream().reduce(0, (sum, b) -> sum + b.cents(), Integer::sum); // => Bill.cents
        bills.stream().sorted((a, b) -> a.cents() - b.cents()).toList().get(0).order().refund(); // => Bill.cents, Bill.order, Order.refund
        bills.sort(Comparator.comparing(b -> b.cents())); // => Bill.cents
        bills.stream().max(Comparator.comparingInt(Bill::cents)).get().order().refund(); // => Bill.cents, Bill.order, Order.refund
        bills.stream().collect(Collectors.groupingBy(b -> b.cents())).forEach((key, value) -> value.get(0).order().refund()); // => Bill.cents, Bill.order, Order.refund
        Consumer<Bill> telling = b -> b.order().refund(); // => Bill.order, Order.refund
    }

    Consumer<Bill> telling() {
        return b -> b.order().refund(); // => Bill.order, Order.refund
    }

    void library(Path path, ExecutorService pool) {
        System.out.println(path.getParent().getFileName());
        pool.submit(() -> lambdas(null, null, null, null)).cancel(true); // => Use.lambdas
        try {
            match(null, null); // => Use.match
        } catch (Failed e) {
            e.order.refund(); // => Failed.order, Order.refund
            System.out.println(e.getMessage());
        } catch (IllegalStateException | NoSuchElementException e) {
            System.out.println(e.getMessage());
        }
    }
}
