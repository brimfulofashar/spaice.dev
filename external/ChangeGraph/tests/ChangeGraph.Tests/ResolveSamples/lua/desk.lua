local Order = require("order")
local ticket = require("ticket")

local function settle(order)
  order:refund() -- => Order.refund?
end

local function run(unknown)
  local a = Order.new(1) -- => Order, Order.new
  a:refund() -- => Order.refund
  a:duplicate():refund() -- => Order.duplicate, Order.refund
  a.store:stash(a) -- => Order.store, Store.stash
  ticket.refund(a) -- => M.refund, ticket
  settle(a) -- => settle
  for _, o in ipairs({ a }) do
    o:refund() -- => Order.refund
  end
  print(a.total) -- => Order.total
  unknown:duplicate() -- => Order.duplicate?
  local refund = 1
  print(refund) -- => none
end
