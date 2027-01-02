source shop.sh

use_it() {
  local found text
  read -r found text <<< "a b"
  echo "$found $text"
  while IFS= read -r line; do refund "$line"; done < <(ls) # => refund
  docker run told cancel
  git commit -m "told cancel"
}
usage() { echo "use"; }
usage # => usage
export LC_ALL=C
echo "$LC_ALL"
