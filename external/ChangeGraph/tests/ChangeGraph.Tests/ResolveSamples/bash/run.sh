source lib/order.sh

till::open() {
  echo "open"
}

close_all() {
  LEVEL="$1" till::open --now # => till::open
  case "$1" in
  now) till::open ;; # => till::open
  esac
}
