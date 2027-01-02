using spaice.dev.Shipping;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ShippingReleasesParts
{
    extension(Parts parts)
    {
        public Releases Releases => parts.App.Get<Releases>();
    }
}
