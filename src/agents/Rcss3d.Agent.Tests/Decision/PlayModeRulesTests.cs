using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>プレイモード名（仕様 §3.2）を自チームのサイドで「自チームの」「相手の」へ読み替える。</summary>
public static class PlayModeRulesTests
{
    /// <summary>サイドに依らない試合進行モード。</summary>
    public class サイドに依らないモード
    {
        /// <summary>試合進行のモードは両サイドで同じ局面になる。</summary>
        [Theory]
        [InlineData("BeforeKickOff", PlayPhase.BeforeKickOff)]
        [InlineData("PlayOn", PlayPhase.PlayOn)]
        [InlineData("GameOver", PlayPhase.GameOver)]
        [InlineData("Unknown", PlayPhase.Unknown)]
        [InlineData("", PlayPhase.Unknown)]
        [InlineData("something_left", PlayPhase.Unknown)]
        public void 両サイドで同じ局面に分類する(string playMode, PlayPhase expected)
        {
            PlayModeRules.Classify(playMode, TeamSide.Left).ShouldBe(new PlayModeInfo(expected, SetPlayKind.None));
            PlayModeRules.Classify(playMode, TeamSide.Right).ShouldBe(new PlayModeInfo(expected, SetPlayKind.None));
        }

        /// <summary><c>null</c> は未知のモードとして扱う。</summary>
        [Fact]
        public void nullは未知のモードになる() =>
            PlayModeRules.Classify(null, TeamSide.Left).Phase.ShouldBe(PlayPhase.Unknown);
    }

    /// <summary>サイド付きのキックオフ・セットプレー・得点。</summary>
    public class サイド付きのモードは自チームのサイドで読み替える
    {
        /// <summary>
        /// 左モードは左チームの、右モードは右チームの再開になる（オフサイドは反則したチームなので逆）。
        /// 右チームでは左右の意味が反転する。
        /// </summary>
        [Theory]
        [InlineData("KickOff_Left", SetPlayKind.KickOff, true)]
        [InlineData("KickOff_Right", SetPlayKind.KickOff, false)]
        [InlineData("KickIn_Left", SetPlayKind.KickIn, true)]
        [InlineData("KickIn_Right", SetPlayKind.KickIn, false)]
        [InlineData("corner_kick_left", SetPlayKind.CornerKick, true)]
        [InlineData("corner_kick_right", SetPlayKind.CornerKick, false)]
        [InlineData("goal_kick_left", SetPlayKind.GoalKick, true)]
        [InlineData("goal_kick_right", SetPlayKind.GoalKick, false)]
        [InlineData("free_kick_left", SetPlayKind.FreeKick, true)]
        [InlineData("free_kick_right", SetPlayKind.FreeKick, false)]
        [InlineData("direct_free_kick_left", SetPlayKind.DirectFreeKick, true)]
        [InlineData("direct_free_kick_right", SetPlayKind.DirectFreeKick, false)]
        [InlineData("offside_left", SetPlayKind.Offside, false)]
        [InlineData("offside_right", SetPlayKind.Offside, true)]
        [InlineData("pass_left", SetPlayKind.Pass, true)]
        [InlineData("pass_right", SetPlayKind.Pass, false)]
        public void 自チームか相手の再開かをサイドで判定する(string playMode, SetPlayKind kind, bool leftTeamRestarts)
        {
            var left = PlayModeRules.Classify(playMode, TeamSide.Left);
            var right = PlayModeRules.Classify(playMode, TeamSide.Right);

            left.Kind.ShouldBe(kind);
            right.Kind.ShouldBe(kind);
            left.IsOwnRestart.ShouldBe(leftTeamRestarts);
            left.IsOpponentRestart.ShouldBe(!leftTeamRestarts);
            right.IsOwnRestart.ShouldBe(!leftTeamRestarts);
            right.IsOpponentRestart.ShouldBe(leftTeamRestarts);
            var isKickOff = kind == SetPlayKind.KickOff;
            left.Phase.ShouldBe(isKickOff
                ? leftTeamRestarts ? PlayPhase.OwnKickOff : PlayPhase.OpponentKickOff
                : leftTeamRestarts ? PlayPhase.OwnSetPlay : PlayPhase.OpponentSetPlay);
            left.IsKickOffPhase.ShouldBe(isKickOff);
            right.IsKickOffPhase.ShouldBe(isKickOff);
        }

        /// <summary>得点は得点したサイドで自チームの得点か失点かになる。</summary>
        [Theory]
        [InlineData("Goal_Left", TeamSide.Left, PlayPhase.GoalScored)]
        [InlineData("Goal_Left", TeamSide.Right, PlayPhase.GoalConceded)]
        [InlineData("Goal_Right", TeamSide.Left, PlayPhase.GoalConceded)]
        [InlineData("Goal_Right", TeamSide.Right, PlayPhase.GoalScored)]
        public void 得点は自チームの得点か失点かになる(string playMode, TeamSide side, PlayPhase expected) =>
            PlayModeRules.Classify(playMode, side).Phase.ShouldBe(expected);

        /// <summary>大文字・小文字の違いは区別しない。</summary>
        [Fact]
        public void 大文字小文字を区別しない() =>
            PlayModeRules.Classify("CORNER_KICK_LEFT", TeamSide.Left).ShouldBe(new PlayModeInfo(PlayPhase.OwnSetPlay, SetPlayKind.CornerKick));

        /// <summary>サイドが未確定なら反則を避けるため相手の再開として扱う。</summary>
        [Theory]
        [InlineData("KickOff_Left")]
        [InlineData("free_kick_right")]
        [InlineData("offside_left")]
        [InlineData("offside_right")]
        public void サイド未確定なら相手の再開として扱う(string playMode) =>
            PlayModeRules.Classify(playMode, TeamSide.Unknown).IsOpponentRestart.ShouldBeTrue();
    }

    /// <summary>局面の補助プロパティ。</summary>
    public class 局面の補助判定
    {
        /// <summary>BeforeKickOff はキックオフの局面、PlayOn と未知のモードは通常のプレー。</summary>
        [Fact]
        public void キックオフ前と通常のプレーを判定する()
        {
            PlayModeRules.Classify("BeforeKickOff", TeamSide.Left).IsKickOffPhase.ShouldBeTrue();
            PlayModeRules.Classify("PlayOn", TeamSide.Left).IsOpenPlay.ShouldBeTrue();
            PlayModeRules.Classify("Unknown", TeamSide.Left).IsOpenPlay.ShouldBeTrue();
            PlayModeRules.Classify("KickIn_Left", TeamSide.Left).IsOpenPlay.ShouldBeFalse();
        }
    }
}
