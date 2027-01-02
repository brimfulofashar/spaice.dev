local Alike = {}
Alike.__index = Alike

function Alike.new()
  local self = setmetatable({}, Alike)
  self.first, self.second, self.ready, self.found = 0, 0, 0, 0
  self.text = 0
  self.kind = 0
  self.shown = 0
  return self
end

function Alike:told() end
function Alike:cancel() end
function Alike:seek() end
function Alike:lines() end

return Alike
