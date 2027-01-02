Order <- R6Class("Order",
  public = list(
    total = 0,
    refund = function() {
      invisible(self)
    }
  )
)

Bill <- R6Class("Bill",
  public = list(
    order = NULL,
    cents = 1,
    initialize = function() {
      self$order <- Order$new()
    }
  )
)
