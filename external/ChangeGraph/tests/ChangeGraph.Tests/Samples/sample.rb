# frozen_string_literal: true

require "json"

VERSION = "1.0"

# An order.
module Shop
  class Order < Base
    attr_reader :items

    TAX = 0.2

    def initialize(items = [])
      @items = items
    end

    def total
      sum = items.sum { |i| i.price }
      sum = sum * (1 + TAX) if taxable?
      sum
    end

    def self.build(*args) = new(*args)

    def each_item
      items.each do |item|
        yield item unless item.nil?
      end
    end

    private

    def note
      <<~TEXT
        end of the note { not a block
      TEXT
    end
  end

  class Error < StandardError; end
end

def helper(x)
  case x
  when 1 then "one"
  else "many"
  end
end
