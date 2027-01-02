setClass("Slip", representation(marks = "numeric"))
read_it <- function(slip) slip@marks # => Slip.marks
read_it(new("Slip", marks = 1)) # => read_it

use_it <- function(frame) {
  settle <- function(bill) bill$order$refund() # => Bill.order, Order.refund
  settle(Bill$new())
  held <- list(first = Bill$new(), second = 2)
  held$first$order$refund() # => Bill.order, Order.refund
  bills <- list(Bill$new())
  lapply(bills, function(b) b$order$refund()) # => Bill.order, Order.refund
  sapply(bills, \(b) b$cents) # => Bill.cents
  for (b in bills) b$order$refund() # => Bill.order, Order.refund
  bills[[1]]$order$refund() # => Bill.order, Order.refund
  table <- data.frame(text = 1, kind = 2)
  table$text
  fit <- lm(text ~ kind, data = table)
  told <- function(ready) ready
  told(1)
}
