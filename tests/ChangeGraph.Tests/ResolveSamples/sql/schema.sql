CREATE TABLE sales.orders (
    id int PRIMARY KEY,
    total numeric
);

CREATE TABLE archive.orders (
    id int
);

CREATE TABLE sales.tickets (
    id int,
    order_id int REFERENCES sales.orders (id) -- => sales.orders, orders.id
);

CREATE FUNCTION sales.order_total(wanted int) RETURNS numeric AS $$
    SELECT total FROM sales.orders o WHERE o.id = wanted -- => sales.orders, orders.id, orders.total
$$ LANGUAGE sql;
