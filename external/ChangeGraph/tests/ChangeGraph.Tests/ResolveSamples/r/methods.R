settle <- function(x, ...) UseMethod("settle")

settle.order <- function(x, ...) {
  character <- 3
  settle.default(x) # => settle.default
}

settle.default <- function(x, ...) {
  order(x)
}

run_settle <- function(x) {
  settle(x) # => settle
  character(1) # => none
}
