package com.example.shop;

import java.util.*;

/**
 * An order with { braces } in its docs.
 */
@Entity
@Table(name = "orders")
public class Order<T extends Item> implements Comparable<Order<T>> {
    private static final long serialVersionUID = 1L;
    private final List<T> items = new ArrayList<>();
    private int count, total;
    private String note = "a; b { c";

    static {
        System.out.println("loaded");
    }

    public Order() {
        this(10);
    }

    @Deprecated
    public Order(int capacity) {
        super();
    }

    @Override
    public int compareTo(Order<T> other) {
        return Integer.compare(count, other.count);
    }

    public <R> List<R> map(java.util.function.Function<T, R> f) {
        return items.stream().map(f).toList();
    }

    abstract void apply(T item) throws Exception;

    public enum Status {
        OPEN("o"), PAID("p");

        private final String code;

        Status(String code) {
            this.code = code;
        }

        public String code() { return code; }
    }

    public interface Listener {
        void changed(Order<?> o);
        default int priority() { return 0; }
    }

    record Line(String sku, int qty) {
        Line {
            Objects.requireNonNull(sku);
        }
    }
}

@interface Audited {
    String value() default "";
}
