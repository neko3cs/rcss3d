namespace Rcss3d.Agent.Skill;

/// <summary>キックの種類（<see cref="KickMotions.Create"/> で動作を作る）。</summary>
public enum KickKind
{
    /// <summary>従来の右足の前方キック（<see cref="KickMotions.BasicKick"/>）。セットプレーの再開とクリアに使う。</summary>
    Basic,

    /// <summary>右足の強いシュート。踏み込みを深く長く取り、速く大きく振り抜く。</summary>
    PowerShot,

    /// <summary>右足の短・中距離パス。全体の動作を短くし、振りを穏やかにして安定性を優先する。</summary>
    Pass,

    /// <summary>右足を内側へ振り、ボールを胴体の左斜め前へ蹴り出す横蹴り。</summary>
    SideLeft,

    /// <summary><see cref="SideLeft"/> の左右鏡像。左足を内側へ振り、ボールを胴体の右斜め前へ蹴り出す。</summary>
    SideRight,
}

/// <summary><see cref="KickKind"/> ごとの特性（蹴り足・蹴り出す方向・FatProxy の強さ）。</summary>
public static class KickKindExtensions
{
    /// <summary>横蹴りがボールを蹴り出す方向の、胴体の向きからのずれの大きさ（deg）。</summary>
    public const double SideKickAngleDeg = 45.0;

    /// <summary>
    /// ボールが飛ぶ方向の胴体の向きからのずれ（deg、左が正）。前方キックは 0、<see cref="KickKind.SideLeft"/> は
    /// +<see cref="SideKickAngleDeg"/>、<see cref="KickKind.SideRight"/> は −<see cref="SideKickAngleDeg"/>。
    /// </summary>
    /// <param name="kind">キックの種類。</param>
    public static double DirectionOffsetDeg(this KickKind kind) => kind switch
    {
        KickKind.SideLeft => SideKickAngleDeg,
        KickKind.SideRight => -SideKickAngleDeg,
        _ => 0.0,
    };

    /// <summary>左足で蹴るか（<see cref="KickKind.SideRight"/> のみ）。それ以外は右足。</summary>
    /// <param name="kind">キックの種類。</param>
    public static bool IsLeftFoot(this KickKind kind) => kind == KickKind.SideRight;

    /// <summary>横蹴り（<see cref="KickKind.SideLeft"/>・<see cref="KickKind.SideRight"/>）か。</summary>
    /// <param name="kind">キックの種類。</param>
    public static bool IsSideKick(this KickKind kind) => kind is KickKind.SideLeft or KickKind.SideRight;

    /// <summary>FatProxy の <c>(proxy kick ...)</c> に使う、最大の強さに対する比（(0, 1]）。</summary>
    /// <param name="kind">キックの種類。</param>
    public static double ProxyPowerRatio(this KickKind kind) => kind switch
    {
        KickKind.Pass => 0.6,
        KickKind.SideLeft or KickKind.SideRight => 0.75,
        _ => 1.0,
    };
}
