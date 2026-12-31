# Shop utilities
library(dplyr)

VERSION <- "1.0"
max_items = 100

#' Total of an order
#' @param items a data frame
order_total <- function(items, tax = 0.2) {
  s <- sum(items$price)
  s * (1 + tax)
}

describe <- function(o) {
  paste("Order { not a block", o$id)
}

setClass("Order", representation(id = "character"))

setGeneric("pay", function(x, ...) standardGeneric("pay"))

Cart <- R6::R6Class("Cart",
  public = list(
    items = NULL,
    add = function(x) {
      self$items <- c(self$items, x)
    }
  )
)

helper <- function(x) x * 2
