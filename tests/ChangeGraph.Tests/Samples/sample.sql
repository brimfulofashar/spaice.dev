-- Schema for the shop
CREATE SCHEMA IF NOT EXISTS shop;

/* Orders placed by customers; semicolons; in comments */
CREATE TABLE shop.orders (
    id SERIAL PRIMARY KEY,
    note TEXT DEFAULT 'a; b',
    total NUMERIC(10, 2) NOT NULL
);

CREATE INDEX idx_orders_total ON shop.orders (total);

create or replace view shop.big_orders as
select * from shop.orders where total > 100;

CREATE OR REPLACE FUNCTION shop.order_total(order_id INT)
RETURNS NUMERIC AS $$
BEGIN
    RETURN (SELECT total FROM shop.orders WHERE id = order_id);
END;
$$ LANGUAGE plpgsql;

INSERT INTO shop.orders (note, total) VALUES ('first', 10);

CREATE TABLE "Line Items" (id INT);

ALTER TABLE shop.orders ADD COLUMN paid BOOLEAN;

CREATE TRIGGER orders_audit AFTER INSERT ON shop.orders
FOR EACH ROW EXECUTE FUNCTION shop.audit();

CREATE TYPE shop.status AS ENUM ('open', 'paid');
