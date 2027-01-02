using spaice.dev.Shipping;

namespace spaice.dev.App.Tests;

/// <summary>The parts of this feature, by name (see <see cref="Parts"/>).</summary>
internal static class ShippingPublishParts
{
    extension(Parts parts)
    {
        public Publishing Publishing => parts.App.Get<Publishing>();
    }
}
