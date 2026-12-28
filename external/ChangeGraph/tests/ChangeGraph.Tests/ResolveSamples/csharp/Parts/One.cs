namespace Shop.Parts;

public partial class Outer
{
    private partial class Inner
    {
        public int Run() => Rest(); // => Outer.Inner.Rest
    }
}
