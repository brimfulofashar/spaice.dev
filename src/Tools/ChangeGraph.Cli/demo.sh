#!/usr/bin/env sh
# Walks through the ideas behind ChangeGraph with the cg CLI.
#   dotnet build && src/Tools/ChangeGraph.Cli/demo.sh [/tmp/cg-demo]
set -eu
ROOT=$(cd "$(dirname "$0")/../../.." && pwd)
CG=${CG:-"$ROOT/src/Tools/ChangeGraph.Cli/bin/Debug/net10.0/cg"}
DIR=${1:-/tmp/cg-demo}
export CG_AUTHOR=${CG_AUTHOR:-demo}

rm -rf "$DIR" && mkdir -p "$DIR" && cd "$DIR"
step() { printf '\n\033[1m== %s\033[0m\n' "$*"; }
replace() { python3 -c "import sys;p,a,b=sys.argv[1:];s=open(p).read();assert a in s,a;open(p,'w').write(s.replace(a,b))" "$@"; }

cat > Invoice.cs <<'EOF'
using System;

namespace Shop
{
    public class InvoiceService
    {
        private decimal rate = 0.05m;

        /// <summary>Tax for an amount.</summary>
        public decimal Calc(decimal amount)
        {
            return amount * rate;
        }

        public decimal Total(decimal amount)
        {
            return amount + Calc(amount);
        }

        public decimal Checkout(decimal amount)
        {
            return Total(amount);
        }
    }
}
EOF

step "init: existing files become release r0; work happens on features"
$CG init
$CG symbols

step "Feature A renames Calc -> CalculateTax and adds a rounding helper"
$CG feature new /A --switch
sed -i 's/Calc(/CalculateTax(/g' Invoice.cs
replace Invoice.cs "        public decimal Checkout" "        public decimal RoundTax(decimal value)
        {
            return Math.Round(value, 2);
        }

        public decimal Checkout"
$CG status
$CG record -m "CalculateTax covers VAT now; add rounding helper"

step "Feature B (from r0) adds a new caller of the OLD name Calc"
$CG feature switch main
$CG feature new /B --switch
replace Invoice.cs "        public decimal Checkout" "        public decimal Discounted(decimal amount)
        {
            return amount * 0.9m + Calc(amount);
        }

        public decimal Checkout"
$CG record -m "Discounted price"

step "Partial pull: B takes only RoundTax from A (not the rename)"
$CG pull A --symbol RoundTax --dry-run
$CG pull A --symbol RoundTax

step "Forward undo: A withdraws RoundTax; B keeps it and becomes its owner"
$CG feature switch A
$CG log
HELPER=$($CG log | awk '/add method RoundTax/ {print $1; exit}')
$CG withdraw "$HELPER" -m "A no longer needs rounding"
grep -c RoundTax Invoice.cs || true
$CG notices --feature B

step "Compose a release from A and B: the rename is replayed onto B's new call"
$CG release trial --features A,B
$CG release create r1 --features A,B
$CG release export r1 "$DIR-r1"
sed -n '/Discounted/,/}/p' "$DIR-r1/Invoice.cs"

step "Operation log: every command is recorded and can be undone or reverted"
$CG op log
