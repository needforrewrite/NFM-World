using NFMWorldLibrary;

namespace NFMWorld;

/// <summary>
/// The wasted-car flame triangle recipe shared by <see cref="Flames"/> and the stage's death-zone
/// fire. phy draws an outer cut-out flame and a brighter inner flame from the same two anchors.
/// </summary>
internal static class DeathFlameGeometry
{
    /// <summary>
    /// phy's <c>Medium.getFlameColors</c>: each channel is scaled by its own snap divisor
    /// (<c>flameSnapDiv</c>, stock 4/3/2) rather than one shared divisor.
    /// </summary>
    public static Color Tint(Color3 color)
    {
        short Channel(int i)
        {
            var div = World.FlameSnapDiv[i];
            if (div <= 0f)
                div = 1f;
            var value = (int)(color[i] + color[i] * (World.Snap[i] / (100f * div)));

            return (short)Math.Clamp(value, 0, 255);
        }

        return (Color)new Color3(Channel(0), Channel(1), Channel(2));
    }

    /// <summary>Writes the nine vertices of one flame pair, returning the new vertex count.</summary>
    public static int Write(
        Span<PositionColorVertex> vertices,
        int offset,
        Vector3 outer0,
        Vector3 outer1,
        Vector3 outer2,
        Vector3 inner0,
        Vector3 inner1,
        Vector3 inner2,
        Color outerColor,
        Color innerColor
    )
    {
        // Outer flame is two triangles so the inner flame's bright core is cut out of it.
        vertices[offset + 0] = new PositionColorVertex(outer0, outerColor);
        vertices[offset + 1] = new PositionColorVertex(outer2, outerColor);
        vertices[offset + 2] = new PositionColorVertex(inner2, outerColor);
        vertices[offset + 3] = new PositionColorVertex(outer1, outerColor);
        vertices[offset + 4] = new PositionColorVertex(outer2, outerColor);
        vertices[offset + 5] = new PositionColorVertex(inner2, outerColor);

        vertices[offset + 6] = new PositionColorVertex(inner0, innerColor);
        vertices[offset + 7] = new PositionColorVertex(inner1, innerColor);
        vertices[offset + 8] = new PositionColorVertex(inner2, innerColor);

        return offset + 9;
    }
}
