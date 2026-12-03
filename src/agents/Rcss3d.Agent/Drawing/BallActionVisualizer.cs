using System.Numerics;
using Rcss3d.Agent.Decision;

namespace Rcss3d.Agent.Drawing;

/// <summary>
/// チェイサーの攻撃意図（<see cref="BallActionPlan"/>）を RoboViz に描く（F-15）: ボールから狙う地点への線
/// （シュートは赤、パスはシアン、ドリブルは黄、クリアは橙）、狙う地点の円、ラベルの注釈。
/// </summary>
public static class BallActionVisualizer
{
    /// <summary>ドリブルの向きを示す線の最大長（m）。行き先が相手ゴールでも遠くまで伸ばさない。</summary>
    public const float DribbleLineLength = 2.0f;

    /// <summary>線を描く高さ（m）。芝に埋もれないよう少し浮かせる。</summary>
    private const float LineHeight = 0.05f;

    /// <summary>攻撃意図の線・円・注釈を描く。<paramref name="drawer"/> が <c>null</c> なら何もしない。</summary>
    /// <param name="drawer">描画器。</param>
    /// <param name="set">描画セット名。</param>
    /// <param name="plan">攻撃意図（自チーム基準の座標）。</param>
    /// <param name="mirror">自チーム基準からフィールド絶対座標への符号（右チームは −1）。</param>
    public static void Draw(IRoboVizDrawer? drawer, string set, BallActionPlan plan, float mirror = 1.0f)
    {
        if (drawer is null)
        {
            return;
        }
        var color = ColorOf(plan.Kind);
        var from = plan.Ball;
        var to = plan.Target;
        if (plan.Kind == BallActionKind.Dribble && Vector2.Distance(from, to) > DribbleLineLength)
        {
            to = from + (Vector2.Normalize(to - from) * DribbleLineLength);
        }
        var fromAbs = from * mirror;
        var toAbs = to * mirror;
        drawer.DrawLine(set, new Vector3(fromAbs, LineHeight), new Vector3(toAbs, LineHeight), 3.0f, color);
        drawer.DrawCircle(set, toAbs, 0.15f, 2.0f, color);
        drawer.DrawAnnotation(set, new Vector3(toAbs, 0.4f), plan.Label, color);
    }

    /// <summary>行動の種類ごとの描画色。</summary>
    /// <param name="kind">行動の種類。</param>
    public static RgbColor ColorOf(BallActionKind kind) => kind switch
    {
        BallActionKind.Shoot => RgbColor.Red,
        BallActionKind.Pass => RgbColor.Cyan,
        BallActionKind.Dribble => RgbColor.Yellow,
        _ => RgbColor.Orange,
    };
}
