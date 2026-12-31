settle <- function(order) {
  order$refund() # => Order.refund?
}

run <- function(unknown) {
  a <- Order$new(1)
  a$refund() # => Order.refund
  make_order()$refund() # => make_order, Order.refund
  a$store$stash(a) # => Order.store, Store.stash
  settle(a) # => settle
  a |> settle() # => settle
  RushOrder$new(1)$refund() # => Order.refund
  sapply(c(1), settle) # => settle
  unknown$duplicate() # => Order.duplicate?
  refund <- 1
  print(refund) # => none
}
