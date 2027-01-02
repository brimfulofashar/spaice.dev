namespace Shop.Parts;

public partial class Outer
{
    private partial class Inner
    {
        public int Run() => Rest(); // => Outer.Inner.Rest
    }
}

public class Box
{
    public int Open() => 1;
}

public class Shelf
{
    private (Box Box, int At)? Find(int id) => null;
    public int Take(int id)
    {
        var found = Find(id); // => Shelf.Find
        return found.Value.Box.Open() + found.Value.At; // => Box.Open
    }
}
