using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Drawing;

/// <summary>24-bit RGB colour used by RoboViz draw commands.</summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static RgbColor White => new(0xFF, 0xFF, 0xFF);
    public static RgbColor Red => new(0xFF, 0x00, 0x00);
    public static RgbColor Green => new(0x00, 0xFF, 0x00);
    public static RgbColor Blue => new(0x00, 0x00, 0xFF);
    public static RgbColor Yellow => new(0xFF, 0xFF, 0x00);
    public static RgbColor Orange => new(0xFF, 0x8C, 0x00);
    public static RgbColor Cyan => new(0x00, 0xFF, 0xFF);
}

/// <summary>
/// RoboViz debug drawing client (specification F-15). Shapes are drawn into a named set and become visible on
/// <see cref="SwapBuffers"/>. Coordinates are absolute field coordinates in metres (callers mirror x/y for the
/// right team). Implementations must never throw from draw calls so that the control loop is unaffected.
/// </summary>
public interface IRoboVizDrawer : IDisposable
{
    void DrawPoint(string set, Vector3 position, float size, RgbColor color);

    void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color);

    /// <summary>Draws a circle on the ground plane (z = 0).</summary>
    void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color);

    void DrawAnnotation(string set, Vector3 position, string text, RgbColor color);

    /// <summary>Sets (or clears when <paramref name="text"/> is <c>null</c>) the overhead annotation of an agent.</summary>
    void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color);

    /// <summary>Shows everything drawn into sets whose name starts with <paramref name="set"/> since the last swap.</summary>
    void SwapBuffers(string set);
}

/// <summary>Drawer used when drawing is disabled.</summary>
public sealed class NullRoboVizDrawer : IRoboVizDrawer
{
    public static NullRoboVizDrawer Instance { get; } = new();

    public void DrawPoint(string set, Vector3 position, float size, RgbColor color)
    {
    }

    public void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color)
    {
    }

    public void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color)
    {
    }

    public void DrawAnnotation(string set, Vector3 position, string text, RgbColor color)
    {
    }

    public void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color)
    {
    }

    public void SwapBuffers(string set)
    {
    }

    public void Dispose()
    {
    }
}
