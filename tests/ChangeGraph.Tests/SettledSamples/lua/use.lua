local shop = require("shop")


local function apart()
  local order, ticket = shop.both() -- => M.both, shop
  order:refund() -- => Order.refund
  ticket:tear() -- => Ticket.tear
  local all = { a = shop.Bill.new() } -- => Bill.new, M.Bill, shop
  for key, value in pairs(all) do
    value.order:refund() -- => Bill.order, Order.refund
  end
  local held = { first = shop.Bill.new() } -- => Bill.new, M.Bill, shop
  held.first.order:refund() -- => Bill.order, Order.refund
  local bills = {}
  bills[#bills + 1] = shop.Bill.new() -- => Bill.new, M.Bill, shop
  table.insert(bills, shop.Bill.new()) -- => Bill.new, M.Bill, shop
  bills[1].order:refund() -- => Bill.order, Order.refund
  table.sort(bills, function(a, b) return a.cents < b.cents end) -- => Bill.cents
end

-- every call gives it a bill, this one in pcall
local function settle(bill)
  return bill.order:refund() -- => Bill.order, Order.refund
end

-- declared first, as the two call each other
local one
local function two(slip, again)
  if again then one(slip) end -- => one
  return slip.order:refund() -- => Bill.order, Order.refund
end
one = function(slip)
  two(slip, false) -- => two
  return slip.order:refund() -- => Bill.order, Order.refund
end

local function library()
  one(shop.Bill.new()) -- => one, Bill.new, M.Bill, shop
  local ok, order = pcall(settle, shop.Bill.new()) -- => settle, Bill.new, M.Bill, shop
  if ok then order:refund() end -- => Order.refund
  local link = io.open("a")
  link:seek("set")
  for line in link:lines() do print(line) end
  local function told(ready) return ready end
  told(1)
  local ok, found = pcall(apart) -- => apart
  print(ok, found)
end

return { apart = apart, library = library } -- => apart, library
