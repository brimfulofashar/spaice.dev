#!/bin/bash
source "$(dirname "$0")/lib/order.sh"

settle() {
  refund "$1" # => refund
  local n=$(total "$1") # => total
  echo "total ${n} $(total 2) in ${store_dir}" # => total, store_dir
  if refund 2 && stash 3; then # => refund, stash
    echo refund stash total # => none
  fi
  local total=4
  echo "$total" # => none
}
