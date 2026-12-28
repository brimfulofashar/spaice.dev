namespace Shop.Data;

public class Order
{
    public int Id { get; set; }
    public decimal Total { get; set; }
    public string Name { get; set; } = "";
    public List<Line> Lines { get; set; } = new();
}

public class Line
{
    public int Count { get; set; }
}

public interface IStore
{
    List<Order> All();
    void Save(Order order);
}
