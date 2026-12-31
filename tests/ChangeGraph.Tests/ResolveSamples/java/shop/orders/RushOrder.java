package shop.orders;

public class RushOrder extends Order {
    @Override
    public Order duplicate() {
        return this;
    }
}
