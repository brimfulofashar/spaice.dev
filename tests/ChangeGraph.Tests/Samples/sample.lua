-- Shop module
local M = {}

local VERSION = "1.0"

--[[ An order
     with a multi-line comment: function end ]]
function M.new(items)
  local self = setmetatable({}, { __index = M })
  self.items = items or {}
  return self
end

function M:total()
  local sum = 0
  for _, item in ipairs(self.items) do
    if item.price then
      sum = sum + item.price
    elseif item.cost then
      sum = sum + item.cost
    end
  end
  return sum
end

local function helper(x)
  local s = [[ text with end and function ]]
  repeat
    x = x - 1
  until x <= 0
  return x
end

M.format = function(o)
  return string.format("%d end", o:total())
end

return M
