using System.Globalization;
using System.Numerics;
using System.Text;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Drawing;

/// <summary>
/// RoboViz 描画コマンド（バイナリ UDP プロトコル）のエンコーダ。
/// 参照: FCP <c>world/commons/Draw.py</c>、UT <c>rvdraw/rvdraw.cc</c>、Magma <c>RoboVizBufferUtil.java</c>。
/// <list type="bullet">
/// <item>バッファ切替: <c>00 00</c> set <c>\0</c></item>
/// <item>円: <c>01 00</c> x y radius thickness rgb set <c>\0</c></item>
/// <item>線: <c>01 01</c> x1 y1 z1 x2 y2 z2 thickness rgb set <c>\0</c></item>
/// <item>点: <c>01 02</c> x y z size rgb set <c>\0</c></item>
/// <item>注釈: <c>02 00</c> x y z rgb text <c>\0</c> set <c>\0</c></item>
/// <item>エージェント注釈: <c>02 01</c> agent rgb text <c>\0</c> ／ 削除: <c>02 02</c> agent</item>
/// </list>
/// 数値はすべて 6 文字の ASCII（C の <c>"%6f"</c> を 6 文字で切り詰め。例: <c>-1.500</c>）。
/// </summary>
internal static class RoboVizPackets
{
    /// <summary>指定セットのバッファ切替（描画内容の表示確定）パケットを生成する。</summary>
    public static byte[] BufferSwap(string set)
    {
        var w = new Writer();
        w.Bytes(0, 0);
        w.String(set);
        return w.ToArray();
    }

    /// <summary>地面（z = 0）上の円パケットを生成する。座標・半径は m。</summary>
    public static byte[] Circle(string set, Vector2 center, float radius, float thickness, RgbColor color)
    {
        var w = new Writer();
        w.Bytes(1, 0);
        w.Floats(center.X, center.Y, radius, thickness);
        w.Color(color);
        w.String(set);
        return w.ToArray();
    }

    /// <summary>3 次元の線分パケットを生成する。座標は m。</summary>
    public static byte[] Line(string set, Vector3 from, Vector3 to, float thickness, RgbColor color)
    {
        var w = new Writer();
        w.Bytes(1, 1);
        w.Floats(from.X, from.Y, from.Z, to.X, to.Y, to.Z, thickness);
        w.Color(color);
        w.String(set);
        return w.ToArray();
    }

    /// <summary>3 次元の点パケットを生成する。座標は m。</summary>
    public static byte[] Point(string set, Vector3 position, float size, RgbColor color)
    {
        var w = new Writer();
        w.Bytes(1, 2);
        w.Floats(position.X, position.Y, position.Z, size);
        w.Color(color);
        w.String(set);
        return w.ToArray();
    }

    /// <summary>指定位置（m）に表示するテキスト注釈パケットを生成する。</summary>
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

    /// <summary>エージェント頭上注釈の設定パケット（<paramref name="text"/> が <c>null</c> なら削除パケット）を生成する。</summary>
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

    /// <summary>エージェント識別バイト。左チームは <c>unum − 1</c>、右チームは <c>unum + 127</c>。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="unum"/> が 1〜127 の範囲外。</exception>
    /// <exception cref="ArgumentException"><paramref name="side"/> が Left/Right 以外。</exception>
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

    /// <summary>C の <c>sprintf("%6f")</c> を 6 文字に切り詰めた形式で数値を整形する。</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> が有限値でない。</exception>
    internal static string FormatFloat(float value)
    {
        if (!float.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "RoboViz coordinates must be finite.");
        }
        return value.ToString("F6", CultureInfo.InvariantCulture)[..6];
    }

    /// <summary>パケットのバイト列を組み立てるバッファ。</summary>
    private sealed class Writer
    {
        /// <summary>組み立て中のバイト列。</summary>
        private readonly List<byte> _buffer = new(64);

        /// <summary>生バイトを追記する。</summary>
        public void Bytes(params ReadOnlySpan<byte> bytes) => _buffer.AddRange(bytes);

        /// <summary>各数値を 6 文字 ASCII で追記する。</summary>
        public void Floats(params ReadOnlySpan<float> values)
        {
            foreach (var v in values)
            {
                _buffer.AddRange(Encoding.ASCII.GetBytes(FormatFloat(v)));
            }
        }

        /// <summary>RGB 3 バイトを追記する。</summary>
        public void Color(RgbColor color) => Bytes(color.R, color.G, color.B);

        /// <summary>ASCII テキスト（NUL は除去、非 ASCII は <c>?</c>）と終端 NUL を追記する。</summary>
        public void String(string text)
        {
            _buffer.AddRange(Encoding.ASCII.GetBytes(text.Replace("\0", string.Empty, StringComparison.Ordinal)));
            _buffer.Add(0);
        }

        /// <summary>組み立てたバイト列を配列として返す。</summary>
        public byte[] ToArray() => [.. _buffer];
    }
}
