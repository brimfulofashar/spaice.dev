local M = {}

local Order = {}
Order.__index = Order
M.Order = Order

function Order.new()
  local self = setmetatable({}, Order)
  self.total = 0
  return self
end

function Order:refund() return self end

local Ticket = {}
Ticket.__index = Ticket
M.Ticket = Ticket

function Ticket.new() return setmetatable({}, Ticket) end
function Ticket:tear() end

local Bill = {}
Bill.__index = Bill
M.Bill = Bill

function Bill.new()
  local self = setmetatable({}, Bill)
  self.order = Order.new() -- => Order, Order.new
  self.cents = 1
  return self
end

function M.both() return Order.new(), Ticket.new() end -- => M, Order, Order.new, Ticket, Ticket.new

return M
