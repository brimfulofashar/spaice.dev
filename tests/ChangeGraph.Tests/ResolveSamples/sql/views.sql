CREATE VIEW sales.big_orders AS
    SELECT o.id, sales.order_total(o.id) -- => sales.order_total, orders.id
    FROM sales.orders o -- => sales.orders
    JOIN archive.orders a ON a.id = o.id; -- => archive.orders, orders.id

CREATE VIEW sales.open_tickets AS
    SELECT 'sales.orders', t.id -- => tickets.id
    FROM tickets t; -- => sales.tickets

CREATE INDEX orders_by_total ON sales.orders (total); -- => sales.orders, orders.total

CREATE VIEW sales.unpaid AS
    SELECT id, name, (SELECT count(*) FROM tickets k WHERE k.id = o.id) AS total -- => sales.tickets, tickets.id, orders.id
    FROM sales.orders o; -- => sales.orders
