package shop;

public record Bill(Order order, int cents, Bill after) { }
