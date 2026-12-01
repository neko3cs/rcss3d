using System.Globalization;
using System.Numerics;
using System.Text;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Drawing;

/// <summary>
/// Encodes RoboViz draw commands (binary UDP protocol, FCP <c>world/commons/Draw.py</c>, UT <c>rvdraw/rvdraw.cc</c>,
/// Magma <c>RoboVizBufferUtil.java</c>):
/// <list type="bullet">
/// <item>buffer swap: <c>00 00</c> set <c>\0</c></item>
/// <item>circle: <c>01 00</c> x y radius thickness rgb set <c>\0</c></item>
/// <item>line: <c>01 01</c> x1 y1 z1 x2 y2 z2 thickness rgb set <c>\0</c></item>
/// <item>point: <c>01 02</c> x y z size rgb set <c>\0</c></item>
/// <item>annotation: <c>02 00</c> x y z rgb text <c>\0</c> set <c>\0</c></item>
/// <item>agent annotation: <c>02 01</c> agent rgb text <c>\0</c> / remove: <c>02 02</c> agent</item>
/// </list>
/// Every number is written as 6 ASCII characters (C <c>"%6f"</c> truncated to 6 chars, e.g. <c>-1.500</c>).
/// </summary>
internal static class RoboVizPackets
{
    public static byte[] BufferSwap(string set)
    {
        var w = new Writer();
        w.Bytes(0, 0);
        w.String(set);
        return w.ToArray();
    }

    public static byte[] Circle(string set, Vector2 center, float radius, float thickness, RgbColor color)
    {
        var w = new Writer();
        w.Bytes(1, 0);
        w.Floats(center.X, center.Y, radius, thickness);
        w.Color(color);
        w.String(set);
        return w.ToArray();
    }

    public static byte[] Line(string set, Vector3 from, Vector3 to, float thickness, RgbColor color)
    {
        var w = new Writer();
        w.Bytes(1, 1);
        w.Floats(from.X, from.Y, from.Z, to.X, to.Y, to.Z, thickness);
        w.Color(color);
        w.String(set);
        return w.ToArray();
    }

    public static byte[] Point(string set, Vector3 position, float size, RgbColor color)
    {
        var w = new Writer();
        w.Bytes(1, 2);
        w.Floats(position.X, position.Y, position.Z, size);
        w.Color(color);
        w.String(set);
        return w.ToArray();
    }

    public static byte[] Annotation(string set, Vector3 position, string text, RgbColor color)
    {
        var w = new Writer();
        w.Bytes(2, 0);
        w.Floats(position.X, position.Y, position.Z);
        w.Color(color);
        w.String(text);
        w.String(set);
        return w.ToArray();
    }

    public static byte[] AgentAnnotation(TeamSide side, int unum, string? text, RgbColor color)
    {
        var w = new Writer();
        if (text is null)
        {
            w.Bytes(2, 2, AgentId(side, unum));
        }
        else
        {
            w.Bytes(2, 1, AgentId(side, unum));
            w.Color(color);
            w.String(text);
        }
        return w.ToArray();
    }

    /// <summary>Agent byte: <c>unum − 1</c> for the left team, <c>unum + 127</c> for the right team.</summary>
    internal static byte AgentId(TeamSide side, int unum)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(unum, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(unum, 127);
        return side switch
        {
            TeamSide.Left => (byte)(unum - 1),
            TeamSide.Right => (byte)(unum + 127),
            _ => throw new ArgumentException("Team side must be Left or Right.", nameof(side)),
        };
    }

    /// <summary>Formats like C <c>sprintf("%6f")</c> truncated to 6 characters.</summary>
    internal static string FormatFloat(float value)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "RoboViz coordinates must be finite.");
        }
        return value.ToString("F6", CultureInfo.InvariantCulture)[..6];
    }

    private sealed class Writer
    {
        private readonly List<byte> _buffer = new(64);

        public void Bytes(params ReadOnlySpan<byte> bytes) => _buffer.AddRange(bytes);

        public void Floats(params ReadOnlySpan<float> values)
        {
            foreach (var v in values)
            {
                _buffer.AddRange(Encoding.ASCII.GetBytes(FormatFloat(v)));
            }
        }

        public void Color(RgbColor color) => Bytes(color.R, color.G, color.B);

        /// <summary>Writes ASCII text (NUL removed, non-ASCII as '?') followed by the NUL terminator.</summary>
        public void String(string text)
        {
            _buffer.AddRange(Encoding.ASCII.GetBytes(text.Replace("\0", string.Empty, StringComparison.Ordinal)));
            _buffer.Add(0);
        }

        public byte[] ToArray() => [.. _buffer];
    }
}
