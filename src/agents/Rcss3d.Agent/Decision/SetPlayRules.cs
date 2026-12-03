using System.Numerics;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Decision;

/// <summary>
/// セットプレー・反則回避（仕様 §1.11）の幾何ルール。目標位置をボール周りの禁止円の外やキックオフ時の自陣へ寄せる純粋関数をまとめる。
/// 座標はすべて自チーム基準のフィールド座標（自陣ゴールが −x）。
/// </summary>
public static class SetPlayRules
{
    /// <summary>サーバーの <c>FreeKickDistance</c>（m）。相手のセットプレー中はボールからこれ以上離れる必要がある。</summary>
    public const double FreeKickDistance = 2.0;

    /// <summary>相手のセットプレー・キックオフ中にボールへ近づかない半径（m、<see cref="FreeKickDistance"/> に余裕を加えたもの）。</summary>
    public const double OpponentRestartKeepOutRadius = 2.3;

    /// <summary>自チームのセットプレー・キックオフ中、キッカー以外の味方がボールから保つ距離（m）。</summary>
    public const double OwnRestartSupportDistance = 2.5;

    /// <summary>通常のプレー中、チェイサーとサポーター 1 人以外がボールへ近づかない半径（m、<c>MaxTouchGroupSize = 2</c> の密集回避）。</summary>
    public const double CrowdingKeepOutRadius = 2.5;

    /// <summary>キックオフの局面で、キッカー以外の選手の目標・経路の x の上限（m、ハーフウェイライン x = 0 の手前に余裕を取る）。</summary>
    public const double KickOffMaxX = -0.15;

    /// <summary>相手の再開時にチェイサー役が立つ、ボールから自陣ゴール方向の距離（m）。禁止円の外でシュートコースを塞ぐ。</summary>
    public const double OpponentRestartMarkDistance = OpponentRestartKeepOutRadius + 0.2;

    /// <summary>禁止円の外へ押し出した目標をフィールド内に収めるときの、ラインからの余白（m）。</summary>
    public const double FieldMargin = 0.3;

    /// <summary>ゼロ除算・方向不定を避けるための距離の下限（m）。</summary>
    private const float Epsilon = 1e-4f;

    /// <summary>円周上の代替点を探すときの角度の刻み（deg）。</summary>
    private const double ProjectionSearchStepDeg = 10.0;

    /// <summary>
    /// <paramref name="point"/> が中心 <paramref name="center"/>・半径 <paramref name="radius"/> の円の内側なら、円周上へ押し出して返す（外側ならそのまま）。
    /// 基準点は <paramref name="point"/>（中心と重なれば <paramref name="fallbackFrom"/>、それも重なれば自陣ゴール中央）で、まず 中心→基準点 の方向の円周上の点を
    /// フィールド内（ラインから <see cref="FieldMargin"/>）に収めて使う。収めた結果が円の内側へ戻る（コーナー・ライン際など）なら、
    /// 円周上を <see cref="ProjectionSearchStepDeg"/> 刻みで探し、フィールド内かつ円の外にある点のうち基準点に最も近いものを使う。
    /// <paramref name="maxX"/> を指定すると、点の x を先に上限で切り、円周上の候補も x ≤ <paramref name="maxX"/> に収めるので、
    /// 戻り値は（解がある限り）自陣制限と禁止円の外の両方を満たす。
    /// </summary>
    /// <param name="point">目標位置（m）。</param>
    /// <param name="center">禁止円の中心（ボール、m）。</param>
    /// <param name="radius">禁止円の半径（m）。</param>
    /// <param name="fallbackFrom">点が中心と重なるときに押し出す方向を決める位置（自機など、m）。</param>
    /// <param name="maxX">x の上限（m、キックオフ時の自陣制限）。<c>null</c> なら制限なし。</param>
    public static Vector2 ProjectOutsideCircle(Vector2 point, Vector2 center, double radius, Vector2 fallbackFrom, double? maxX = null)
    {
        var r = (float)radius;
        if (maxX is { } limit && point.X > limit)
        {
            point = ClampToOwnHalf(point, limit);
        }
        if (Vector2.Distance(point, center) >= r && (maxX is null || point.X <= maxX))
        {
            return point;
        }
        var reference = Vector2.Distance(point, center) >= Epsilon ? point
            : Vector2.Distance(fallbackFrom, center) >= Epsilon ? fallbackFrom
            : GoalkeeperBehavior.OwnGoalCenter;
        var toReference = reference - center;
        var baseAngle = toReference.Length() >= Epsilon ? Math.Atan2(toReference.Y, toReference.X) : Math.PI;

        var first = OnCircle(baseAngle);
        if (Vector2.Distance(first, center) >= r - 1e-3f)
        {
            return first;
        }
        Vector2? best = null;
        var bestDistance = float.PositiveInfinity;
        var steps = (int)(360.0 / ProjectionSearchStepDeg);
        for (var i = 1; i < steps; i++)
        {
            var candidate = OnCircle(baseAngle + double.DegreesToRadians(i * ProjectionSearchStepDeg));
            if (Vector2.Distance(candidate, center) < r - 1e-3f)
            {
                continue;
            }
            var distance = Vector2.Distance(candidate, reference);
            if (distance < bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }
        return best ?? first;

        Vector2 OnCircle(double angle)
        {
            var (s, c) = Math.SinCos(angle);
            var onCircle = ClampToField(center + new Vector2((float)(c * r), (float)(s * r)));
            return maxX is { } m ? ClampToOwnHalf(onCircle, m) : onCircle;
        }
    }

    /// <summary>点をフィールド内（ラインから <see cref="FieldMargin"/> 内側）に収める。</summary>
    public static Vector2 ClampToField(Vector2 point)
    {
        var maxX = (float)((FieldLandmarks.FieldLength / 2.0) - FieldMargin);
        var maxY = (float)((FieldLandmarks.FieldWidth / 2.0) - FieldMargin);
        return new Vector2(Math.Clamp(point.X, -maxX, maxX), Math.Clamp(point.Y, -maxY, maxY));
    }

    /// <summary>点の x を <paramref name="maxX"/> 以下に収める（キックオフ時の自陣制限）。</summary>
    public static Vector2 ClampToOwnHalf(Vector2 point, double maxX = KickOffMaxX) =>
        new(Math.Min(point.X, (float)maxX), point.Y);

    /// <summary>
    /// 相手の再開時にチェイサー役が立つ位置: ボールから自陣ゴール方向へ <see cref="OpponentRestartMarkDistance"/> 離れた点（禁止円の外）。
    /// </summary>
    /// <param name="ball">ボール位置（m）。</param>
    public static Vector2 OpponentRestartMarkPosition(Vector2 ball)
    {
        var toGoal = GoalkeeperBehavior.OwnGoalCenter - ball;
        var length = toGoal.Length();
        var direction = length < Epsilon ? -Vector2.UnitX : toGoal / length;
        var mark = ClampToField(ball + (direction * (float)OpponentRestartMarkDistance));
        return ProjectOutsideCircle(mark, ball, OpponentRestartKeepOutRadius, mark);
    }
}
