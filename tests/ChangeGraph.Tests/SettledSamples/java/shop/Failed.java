package shop;

public class Failed extends RuntimeException {
    public final Order order;

    public Failed(Order order) { this.order = order; } // => Failed.order
}
