using System;

namespace CX_RAI.Services
{
    // No platform types: the same pointer ownership rules apply to mouse, pen and touch.
    internal sealed class PointerLightInteraction
    {
        internal bool Visible { get; private set; }
        internal uint? ContactId { get; private set; }
        internal double X { get; private set; }
        internal double Y { get; private set; }

        internal static bool InsideEdge(double x, double y, double width, double height, double radius) =>
            x >= 0 && y >= 0 && x < width && y < height &&
            Math.Min(Math.Min(x, width - x), Math.Min(y, height - y)) <= radius;

        internal bool Move(uint id, bool mouse, bool inContact, double x, double y)
        {
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) return false;
            if (ContactId.HasValue && ContactId.Value != id) return false;
            if (!mouse && !inContact) { End(id, false); return false; }
            if (!mouse) ContactId = id;
            X = x; Y = y; Visible = true;
            return true;
        }

        internal void End(uint id, bool keepMouseHover)
        {
            if (ContactId.HasValue && ContactId.Value != id) return;
            ContactId = null;
            if (!keepMouseHover) Visible = false;
        }

        internal void Suspend() { Visible = false; }
        internal void Hide() { ContactId = null; Visible = false; }
    }
}
