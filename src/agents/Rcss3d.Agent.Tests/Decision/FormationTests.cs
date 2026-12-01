using System.Numerics;
using Rcss3d.Agent.Decision;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>フォーメーション（F-13）: ボール位置に追従する 11 枠の目標位置とキックオフ配置。</summary>
public static class FormationTests
{
    /// <summary>フィールド内（余白込み）の x の上限（m）。</summary>
    private const float MaxX = 15f - (float)Formation.FieldMargin;

    /// <summary>フィールド内（余白込み）の y の上限（m）。</summary>
    private const float MaxY = 10f - (float)Formation.FieldMargin;

    public class 四三三の十一枠を役割付きで返す
    {
        [Fact]
        public void GK一人とDF四人とMF三人とFW三人の枠を枠番号順に返す()
        {
            var slots = Formation.ComputeSlots(Vector2.Zero);

            slots.Count.ShouldBe(Formation.SlotCount);
            slots.Select(s => s.Index).ShouldBe(Enumerable.Range(0, 11));
            slots[0].Role.ShouldBe(TeamRole.Goalkeeper);
            slots.Count(s => s.Role == TeamRole.Defender).ShouldBe(4);
            slots.Count(s => s.Role == TeamRole.Supporter).ShouldBe(3);
            slots.Count(s => s.Role == TeamRole.Forward).ShouldBe(3);
        }

        [Fact]
        public void GK以外の枠の優先順は十枠を重複なく一度ずつ含みMF中央から始まる()
        {
            Formation.FieldSlotPriority.Count.ShouldBe(10);
            Formation.FieldSlotPriority.Distinct().Count().ShouldBe(10);
            Formation.FieldSlotPriority.ShouldNotContain(0);
            Formation.FieldSlotPriority[0].ShouldBe(6);
        }
    }

    public class ボール位置に応じて目標位置をずらす
    {
        [Fact]
        public void ボールが相手陣へ進むとフィールドプレーヤー全員が前へ上がる()
        {
            var center = Formation.ComputeSlots(Vector2.Zero);
            var attack = Formation.ComputeSlots(new Vector2(8f, 0f));

            for (var i = 1; i < Formation.SlotCount; i++)
            {
                attack[i].Position.X.ShouldBeGreaterThan(center[i].Position.X);
            }
        }

        [Fact]
        public void ボール位置のわずかな変化には目標位置もわずかしか変わらず滑らかに追従する()
        {
            var a = Formation.ComputeSlots(new Vector2(3f, 2f));
            var b = Formation.ComputeSlots(new Vector2(3.1f, 2.1f));

            for (var i = 0; i < Formation.SlotCount; i++)
            {
                Vector2.Distance(a[i].Position, b[i].Position).ShouldBeLessThanOrEqualTo(0.15f);
            }
        }

        [Theory]
        [InlineData(15.0, 10.0)]
        [InlineData(-15.0, -10.0)]
        [InlineData(15.0, -10.0)]
        [InlineData(-15.0, 10.0)]
        public void ボールがフィールドの隅にあっても全枠をフィールド内に収める(double bx, double by)
        {
            foreach (var slot in Formation.ComputeSlots(new Vector2((float)bx, (float)by)))
            {
                slot.Position.X.ShouldBeInRange(-MaxX, MaxX);
                slot.Position.Y.ShouldBeInRange(-MaxY, MaxY);
            }
        }

        [Theory]
        [InlineData(-14.0, 9.0)]
        [InlineData(10.0, -9.0)]
        [InlineData(0.0, 0.0)]
        public void GKは常に自陣ゴール前に留まりフィールドプレーヤーはGKより前にいる(double bx, double by)
        {
            var slots = Formation.ComputeSlots(new Vector2((float)bx, (float)by));

            var gk = slots[0].Position;
            gk.X.ShouldBe((float)Formation.GoalkeeperX);
            Math.Abs(gk.Y).ShouldBeLessThanOrEqualTo((float)Formation.GoalkeeperMaxY);
            slots.Skip(1).ShouldAllBe(s => s.Position.X > gk.X);
        }

        [Fact]
        public void 非有限のボール位置は原点とみなす() =>
            Formation.ComputeSlots(new Vector2(float.NaN, 1f)).ShouldBe(Formation.ComputeSlots(Vector2.Zero));
    }

    public class キックオフ配置を返す
    {
        [Fact]
        public void 全員の配置が自陣のセンターサークル手前でGKは自陣ゴール前で重ならない()
        {
            var positions = Enumerable.Range(1, 11).Select(Formation.KickOffPosition).ToList();

            positions.ShouldAllBe(p => p.X <= Formation.KickOffMaxX);
            positions[0].X.ShouldBeLessThan(-13f);
            positions.Distinct().Count().ShouldBe(11);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(12)]
        public void 範囲外の背番号はArgumentOutOfRangeExceptionで拒否する(int unum) =>
            Should.Throw<ArgumentOutOfRangeException>(() => Formation.KickOffPosition(unum));
    }

    public class 役割の表示ラベルを返す
    {
        [Theory]
        [InlineData(TeamRole.Goalkeeper, "GK")]
        [InlineData(TeamRole.Chaser, "CH")]
        [InlineData(TeamRole.Defender, "DF")]
        [InlineData(TeamRole.Supporter, "SP")]
        [InlineData(TeamRole.Forward, "FW")]
        public void 役割ごとに二文字のラベルを返す(TeamRole role, string expected) =>
            role.ToLabel().ShouldBe(expected);
    }
}
