#!/bin/bash
store_dir=/tmp/orders

stash() {
  echo "$1" >> "$store_dir/log" # => store_dir
}

refund() {
  local order=$1
  stash "$order" # => stash
}

total() {
  echo 3
}
