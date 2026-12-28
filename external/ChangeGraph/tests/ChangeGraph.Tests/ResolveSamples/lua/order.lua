local Store = {}
Store.__index = Store

function Store.new()
  return setmetatable({}, Store)
end

function Store:stash(order)
  return order
end

local Order = {}
Order.__index = Order

function Order.new(store)
  local self = setmetatable({}, Order)
  self.store = Store.new()
  self.total = 0
  return self
end

function Order:refund()
  return self.store:stash(self) -- => Order.store, Store.stash
end

function Order:duplicate()
  return Order.new(self.store) -- => Order, Order.new, Order.store
end

return Order
