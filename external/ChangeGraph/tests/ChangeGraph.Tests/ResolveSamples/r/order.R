Store <- R6Class("Store",
  public = list(
    stash = function(order) {
      order
    }
  )
)

Order <- R6Class("Order",
  public = list(
    store = NULL,
    total = 0,
    initialize = function(store) {
      self$store <- Store$new()
    },
    refund = function() {
      self$store$stash(self) # => Store.stash
    },
    duplicate = function() {
      Order$new(1)
    }
  )
)

RushOrder <- R6Class("RushOrder", inherit = Order)

make_order <- function() {
  Order$new(1)
}
