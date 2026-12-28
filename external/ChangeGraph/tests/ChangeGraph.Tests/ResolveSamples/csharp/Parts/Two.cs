namespace Shop.Parts;

public partial class Outer
{
    private partial class Inner
    {
        private int _left = 3;

        private int Rest() => _left; // => Outer.Inner._left
    }
}
