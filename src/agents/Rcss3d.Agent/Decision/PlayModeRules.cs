using Rcss3d.Agent.Communication;

namespace Rcss3d.Agent.Decision;

/// <summary>自チームから見た試合の局面（仕様 §3.2 のプレイモードをサイドで読み替えたもの）。</summary>
public enum PlayPhase
{
    /// <summary>未知のプレイモード（<c>Unknown</c> など）。通常のプレーと同じに扱う。</summary>
    Unknown,

    /// <summary>キックオフ前（<c>BeforeKickOff</c>）。</summary>
    BeforeKickOff,

    /// <summary>通常のプレー（<c>PlayOn</c>）。</summary>
    PlayOn,

    /// <summary>自チームのキックオフ。</summary>
    OwnKickOff,

    /// <summary>相手チームのキックオフ。</summary>
    OpponentKickOff,

    /// <summary>自チームのセットプレー（キックイン・コーナーキック・ゴールキック・フリーキック・相手のオフサイド・パスモード）。</summary>
    OwnSetPlay,

    /// <summary>相手チームのセットプレー。</summary>
    OpponentSetPlay,

    /// <summary>自チームが得点した直後（<c>Goal_*</c>）。</summary>
    GoalScored,

    /// <summary>相手チームが得点した直後（<c>Goal_*</c>）。</summary>
    GoalConceded,

    /// <summary>試合終了（<c>GameOver</c>）。</summary>
    GameOver,
}

/// <summary>キックオフ・セットプレーの種類。</summary>
public enum SetPlayKind
{
    /// <summary>セットプレーではない。</summary>
    None,

    /// <summary>キックオフ（<c>KickOff_*</c>）。</summary>
    KickOff,

    /// <summary>キックイン（<c>KickIn_*</c>）。</summary>
    KickIn,

    /// <summary>コーナーキック（<c>corner_kick_*</c>）。</summary>
    CornerKick,

    /// <summary>ゴールキック（<c>goal_kick_*</c>）。</summary>
    GoalKick,

    /// <summary>間接フリーキック（<c>free_kick_*</c>）。</summary>
    FreeKick,

    /// <summary>直接フリーキック（<c>direct_free_kick_*</c>）。</summary>
    DirectFreeKick,

    /// <summary>オフサイド後のフリーキック（<c>offside_*</c>。サイドは反則したチーム）。</summary>
    Offside,

    /// <summary>パスモード（<c>pass_*</c>）。</summary>
    Pass,
}

/// <summary>プレイモードの分類結果。</summary>
/// <param name="Phase">自チームから見た局面。</param>
/// <param name="Kind">キックオフ・セットプレーの種類（それ以外は <see cref="SetPlayKind.None"/>）。</param>
public readonly record struct PlayModeInfo(PlayPhase Phase, SetPlayKind Kind)
{
    /// <summary>自チームがボールを蹴って再開する局面（自チームのキックオフ・セットプレー）か。</summary>
    public bool IsOwnRestart => Phase is PlayPhase.OwnKickOff or PlayPhase.OwnSetPlay;

    /// <summary>相手チームがボールを蹴って再開する局面（相手のキックオフ・セットプレー）か。ボールから <c>FreeKickDistance</c> 離れる必要がある。</summary>
    public bool IsOpponentRestart => Phase is PlayPhase.OpponentKickOff or PlayPhase.OpponentSetPlay;

    /// <summary>キックオフの制約（相手陣への進入禁止）が掛かる局面（<c>BeforeKickOff</c> と両チームのキックオフ）か。</summary>
    public bool IsKickOffPhase => Phase is PlayPhase.BeforeKickOff or PlayPhase.OwnKickOff or PlayPhase.OpponentKickOff;

    /// <summary>通常のプレー（<c>PlayOn</c> または未知のモード）か。密集回避の対象になる。</summary>
    public bool IsOpenPlay => Phase is PlayPhase.PlayOn or PlayPhase.Unknown;
}

/// <summary>
/// サーバーのプレイモード名（仕様 §3.2）を自チームのサイドで「自チームの」「相手の」へ読み替える（FCP <c>World_Parser.py</c> の
/// <c>LEFT_PLAY_MODE_TO_ID</c> 等に相当）。大文字・小文字の違いは区別しない。
/// <list type="bullet">
/// <item><c>offside_left</c> は左チームのオフサイド反則なので、右チームのフリーキックになる（UT <c>isOffensiveStandardPlay</c>・
/// FCP <c>M_THEIR_OFFSIDE</c> と同じ）。他のセットプレーはサイドが蹴るチームを表す。</item>
/// <item>サイドが未確定（<see cref="TeamSide.Unknown"/>）のときのサイド付きモードは、反則（強制移動）を避けるため相手側として扱う。</item>
/// </list>
/// </summary>
public static class PlayModeRules
{
    /// <summary>サイド付きセットプレーのモード名の接頭辞（小文字、末尾の <c>_left</c>/<c>_right</c> を除いたもの）と種類。</summary>
    private static readonly Dictionary<string, SetPlayKind> SidedModes = new(StringComparer.Ordinal)
    {
        ["kickoff"] = SetPlayKind.KickOff,
        ["kickin"] = SetPlayKind.KickIn,
        ["corner_kick"] = SetPlayKind.CornerKick,
        ["goal_kick"] = SetPlayKind.GoalKick,
        ["free_kick"] = SetPlayKind.FreeKick,
        ["direct_free_kick"] = SetPlayKind.DirectFreeKick,
        ["offside"] = SetPlayKind.Offside,
        ["pass"] = SetPlayKind.Pass,
    };

    /// <summary>プレイモード名 <paramref name="playMode"/> を自チームのサイド <paramref name="side"/> で分類する。</summary>
    /// <param name="playMode">サーバーの <c>GS pm</c>（例: <c>KickIn_Left</c>、<c>corner_kick_right</c>）。</param>
    /// <param name="side">自チームのサイド。</param>
    public static PlayModeInfo Classify(string? playMode, TeamSide side)
    {
        var mode = (playMode ?? string.Empty).Trim().ToLowerInvariant();
        switch (mode)
        {
            case "beforekickoff":
                return new(PlayPhase.BeforeKickOff, SetPlayKind.None);
            case "playon":
                return new(PlayPhase.PlayOn, SetPlayKind.None);
            case "gameover":
                return new(PlayPhase.GameOver, SetPlayKind.None);
        }

        TeamSide modeSide;
        string prefix;
        if (mode.EndsWith("_left", StringComparison.Ordinal))
        {
            modeSide = TeamSide.Left;
            prefix = mode[..^"_left".Length];
        }
        else if (mode.EndsWith("_right", StringComparison.Ordinal))
        {
            modeSide = TeamSide.Right;
            prefix = mode[..^"_right".Length];
        }
        else
        {
            return new(PlayPhase.Unknown, SetPlayKind.None);
        }

        // サイドが未確定なら「自チームのもの」とは判定しない（相手の再開扱いで安全側に倒す）。
        var ours = side != TeamSide.Unknown && side == modeSide;
        if (prefix == "goal")
        {
            return new(ours ? PlayPhase.GoalScored : PlayPhase.GoalConceded, SetPlayKind.None);
        }
        if (!SidedModes.TryGetValue(prefix, out var kind))
        {
            return new(PlayPhase.Unknown, SetPlayKind.None);
        }
        if (kind == SetPlayKind.Offside && side != TeamSide.Unknown)
        {
            // サイドは反則したチーム。蹴るのは相手側。
            ours = !ours;
        }
        return kind == SetPlayKind.KickOff
            ? new(ours ? PlayPhase.OwnKickOff : PlayPhase.OpponentKickOff, kind)
            : new(ours ? PlayPhase.OwnSetPlay : PlayPhase.OpponentSetPlay, kind);
    }
}
