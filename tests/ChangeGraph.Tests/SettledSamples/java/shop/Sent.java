package shop;

public record Sent(Ticket to, int days) implements Step { }
