using System.Numerics;
using Rcss3d.Agent.Decision;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>動的ロール割り当て（F-13）: チェイサー選出・GK 固定・ハンガリー法によるフォーメーション最適化。</summary>
public static class RoleAssignmentTests
{
    public class 状況と人数に応じて役割を割り当てる
    {
        [Fact]
        public void 選手1人だけなら1対1と同様に自分がチェイサーになる()
        {
            var result = RoleAssignment.Assign([new TeamPlayer(2, new Vector2(-2f, 0f), false)], new Vector2(0f, 0f));

            result.ChaserUnum.ShouldBe(2);
            var role = result.For(2).ShouldNotBeNull();
            role.Role.ShouldBe(TeamRole.Chaser);
            role.Target.ShouldBe(new Vector2(0f, 0f));
            role.SlotIndex.ShouldBeNull();
        }

        [Fact]
        public void GK1人しかいなければボールが遠くてもGKがチェイサーになる()
        {
            var result = RoleAssignment.Assign([new TeamPlayer(1, new Vector2(-14f, 0f), false)], new Vector2(5f, 0f));

            result.ChaserUnum.ShouldBe(1);
            result.For(1).ShouldNotBeNull().Role.ShouldBe(TeamRole.Chaser);
        }

        [Fact]
        public void ボールが自陣ペナルティエリア外ならGKはチェイサーに選ばれずGK枠に固定される()
        {
            TeamPlayer[] team =
            [
                new(1, new Vector2(-12.5f, 0f), false),
                new(2, new Vector2(-5.0f, 0f), false),
            ];

            var result = RoleAssignment.Assign(team, new Vector2(-12.0f, 0f));

            result.ChaserUnum.ShouldBe(2);
            result.For(1).ShouldNotBeNull().Role.ShouldBe(TeamRole.Goalkeeper);
            result.For(1)!.Value.SlotIndex.ShouldBe(0);
            result.For(2).ShouldNotBeNull().Role.ShouldBe(TeamRole.Chaser);
        }

        [Fact]
        public void ボールが自陣ペナルティエリア内でGKが最も近ければGKがチェイサーになる()
        {
            TeamPlayer[] team =
            [
                new(1, new Vector2(-14.0f, 0f), false),
                new(2, new Vector2(-8.0f, 0f), false),
            ];

            var result = RoleAssignment.Assign(team, new Vector2(-13.5f, 0.5f));

            result.ChaserUnum.ShouldBe(1);
            result.For(1).ShouldNotBeNull().Role.ShouldBe(TeamRole.Chaser);
            result.For(2).ShouldNotBeNull().Role.ShouldNotBe(TeamRole.Goalkeeper);
        }

        [Fact]
        public void 転倒中の選手にはペナルティが加算され直立中の味方がチェイサーになる()
        {
            TeamPlayer[] team =
            [
                new(2, new Vector2(-0.5f, 0f), true),
                new(3, new Vector2(-2.0f, 0f), false),
            ];

            var result = RoleAssignment.Assign(team, Vector2.Zero);

            result.ChaserUnum.ShouldBe(3);
            result.For(3).ShouldNotBeNull().Role.ShouldBe(TeamRole.Chaser);
            result.For(2).ShouldNotBeNull().Role.ShouldNotBe(TeamRole.Chaser);
        }

        [Fact]
        public void 同距離なら背番号の小さい選手が決定的にチェイサーに選ばれる()
        {
            TeamPlayer[] team =
            [
                new(9, new Vector2(-2f, 0f), false),
                new(4, new Vector2(2f, 0f), false),
            ];

            var result = RoleAssignment.Assign(team, Vector2.Zero);

            result.ChaserUnum.ShouldBe(4);
        }

        [Fact]
        public void ボールが不明ならチェイサーを選ばず全員をフォーメーション枠へ割り当てる()
        {
            TeamPlayer[] team =
            [
                new(1, new Vector2(-14f, 0f), false),
                new(2, new Vector2(-5f, 1f), false),
                new(3, new Vector2(-1f, -1f), false),
            ];

            var result = RoleAssignment.Assign(team, null);

            result.ChaserUnum.ShouldBeNull();
            result.For(1).ShouldNotBeNull().Role.ShouldBe(TeamRole.Goalkeeper);
            result.Roles.Values.ShouldAllBe(r => r.Role != TeamRole.Chaser);
            result.Roles.Values.Select(r => r.SlotIndex).Distinct().Count().ShouldBe(3);
        }

        [Fact]
        public void フル11人チームでチェイサー1人とGK1人と残り9枠が重複なく割り当てられる()
        {
            var team = Enumerable.Range(1, 11)
                .Select(u => new TeamPlayer(u, Formation.KickOffPosition(u), false))
                .ToList();

            var result = RoleAssignment.Assign(team, new Vector2(0f, 0f));

            result.Roles.Count.ShouldBe(11);
            result.ChaserUnum.ShouldBe(10); // キックオフ配置 (-0.5, 0) でボールに最も近い
            result.For(1).ShouldNotBeNull().Role.ShouldBe(TeamRole.Goalkeeper);
            var assignedSlots = result.Roles.Values.Where(r => r.SlotIndex is not null).Select(r => r.SlotIndex!.Value).ToList();
            assignedSlots.Count.ShouldBe(10);
            assignedSlots.Distinct().Count().ShouldBe(10);
        }

        [Fact]
        public void 範囲外の背番号や非有限座標や重複背番号は無視して割り当てる()
        {
            TeamPlayer[] team =
            [
                new(0, Vector2.Zero, false),
                new(12, Vector2.Zero, false),
                new(3, new Vector2(float.NaN, 0f), false),
                new(5, new Vector2(-1f, 0f), false),
                new(5, new Vector2(10f, 0f), false),
            ];

            var result = RoleAssignment.Assign(team, Vector2.Zero);

            result.Roles.Keys.ShouldBe([5]);
            result.ChaserUnum.ShouldBe(5);
        }
    }

    public class ハンガリー法で総コスト最小の割り当てを解く
    {
        [Fact]
        public void 正方行列の最適割り当てが総当たり最小と一致する()
        {
            double[,] cost =
            {
                { 9, 2, 7, 8 },
                { 6, 4, 3, 7 },
                { 5, 8, 1, 8 },
                { 7, 6, 9, 4 },
            };

            var assignment = RoleAssignment.SolveAssignment(cost);

            assignment.Distinct().Count().ShouldBe(4);
            var total = Enumerable.Range(0, 4).Sum(i => cost[i, assignment[i]]);
            total.ShouldBe(13.0, 1e-9); // 0→1(2) + 1→0(6) + 2→2(1) + 3→3(4) = 13
        }

        [Fact]
        public void 行数が列数より少ない矩形行列でも最小コストの割り当てを返す()
        {
            double[,] cost =
            {
                { 10, 1, 5, 8 },
                { 2, 9, 3, 7 },
            };

            var assignment = RoleAssignment.SolveAssignment(cost);

            assignment.ShouldBe([1, 0]);
        }

        [Fact]
        public void 行数が列数を超えるか非有限コストを含むとArgumentExceptionを投げる()
        {
            Should.Throw<ArgumentException>(() => RoleAssignment.SolveAssignment(new double[3, 2]));
            Should.Throw<ArgumentException>(() => RoleAssignment.SolveAssignment(new[,] { { 1.0, double.NaN }, { 2.0, 3.0 } }));
        }
    }
}
