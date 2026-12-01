using System.Numerics;
using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Drawing;

/// <summary>RoboViz 描画コマンドで使う 24 ビット RGB 色。</summary>
/// <param name="R">赤成分（0〜255）。</param>
/// <param name="G">緑成分（0〜255）。</param>
/// <param name="B">青成分（0〜255）。</param>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    /// <summary>白。</summary>
    public static RgbColor White => new(0xFF, 0xFF, 0xFF);

    /// <summary>赤。</summary>
    public static RgbColor Red => new(0xFF, 0x00, 0x00);

    /// <summary>緑。</summary>
    public static RgbColor Green => new(0x00, 0xFF, 0x00);

    /// <summary>青。</summary>
    public static RgbColor Blue => new(0x00, 0x00, 0xFF);

    /// <summary>黄。</summary>
    public static RgbColor Yellow => new(0xFF, 0xFF, 0x00);

    /// <summary>橙。</summary>
    public static RgbColor Orange => new(0xFF, 0x8C, 0x00);

    /// <summary>シアン。</summary>
    public static RgbColor Cyan => new(0x00, 0xFF, 0xFF);

    /// <summary>マゼンタ（フォーメーション目標・味方から聞いたボールの描画に使う）。</summary>
    public static RgbColor Magenta => new(0xFF, 0x00, 0xFF);
}

/// <summary>
/// RoboViz デバッグ描画クライアント（仕様 F-15）。図形は名前付きセットに描かれ、<see cref="SwapBuffers"/> で表示される。
/// 座標はフィールド絶対座標（m。右チームは呼び出し側で x/y を反転）。制御ループを妨げないよう描画呼び出しは例外を投げてはならない。
/// </summary>
public interface IRoboVizDrawer : IDisposable
{
    /// <summary>点を描く。座標は m。</summary>
    void DrawPoint(string set, Vector3 position, float size, RgbColor color);

    /// <summary>線分を描く。座標は m。</summary>
    void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color);

    /// <summary>地面（z = 0）上に円を描く。座標・半径は m。</summary>
    void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color);

    /// <summary>指定位置（m）にテキスト注釈を描く。</summary>
    void DrawAnnotation(string set, Vector3 position, string text, RgbColor color);

    /// <summary>エージェントの頭上注釈を設定する（<paramref name="text"/> が <c>null</c> なら消去）。</summary>
    void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color);

    /// <summary>前回の切替以降に、名前が <paramref name="set"/> で始まるセットへ描いた内容を表示する。</summary>
    void SwapBuffers(string set);
}

/// <summary>描画無効時に使う、何もしない描画器。</summary>
public sealed class NullRoboVizDrawer : IRoboVizDrawer
{
    /// <summary>共有インスタンス。</summary>
    public static NullRoboVizDrawer Instance { get; } = new();

    /// <summary>何もしない。</summary>
    public void DrawPoint(string set, Vector3 position, float size, RgbColor color)
    {
    }

    /// <summary>何もしない。</summary>
    public void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color)
    {
    }

    /// <summary>何もしない。</summary>
    public void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color)
    {
    }

    /// <summary>何もしない。</summary>
    public void DrawAnnotation(string set, Vector3 position, string text, RgbColor color)
    {
    }

    /// <summary>何もしない。</summary>
    public void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color)
    {
    }

    /// <summary>何もしない。</summary>
    public void SwapBuffers(string set)
    {
    }

    /// <summary>何もしない（解放するリソースなし）。</summary>
    public void Dispose()
    {
    }
}
