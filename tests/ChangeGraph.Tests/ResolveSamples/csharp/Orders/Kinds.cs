namespace Shop.Orders;

public enum Shade { Red, Green }

public class Painted
{
    public Shade Shade { get; set; }

    public Shade Next(Shade other) => Shade == Shade.Red ? other : Shade.Green; // => Painted.Shade, Shade.Green, Shade.Red

    private Painted other;
    private bool Dry => true;

    public int Check(int a)
    {
        if (other.Dry && Known(a, out var b) is { } c) return c; // => Painted.Dry, Painted.Known, Painted.other
        using var held = Opened(a); // => Painted.Opened
        return 0;
    }

    private System.IDisposable Opened(int a) => null;

    private int? Known(int a, out int b) { b = a; return a; }
}
