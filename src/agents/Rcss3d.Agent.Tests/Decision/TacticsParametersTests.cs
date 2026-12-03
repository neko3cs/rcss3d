using System.Globalization;
using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>戦術パラメータ（Issue #24）: 外部 JSON からの読み込み・検証と、Formation / RoleAssignment / SoccerDecisionMaker への反映。</summary>
public static class TacticsParametersTests
{
    public class JSONの読み書き
    {
        [Fact]
        public void 既定値を書き出して読み戻すと元と一致する()
        {
            var json = SkillParameterFiles.ToJson(TacticsParameters.Default);

            json.ShouldContain("\"defenderShiftX\"");
            SkillParameterFiles.Parse(json, new TacticsParameters { FallenPenalty = 5.0 }).ShouldBe(TacticsParameters.Default);
        }

        [Fact]
        public void 既定値は検証を通る()
        {
            Should.NotThrow(() => SkillParameterFiles.Validate(TacticsParameters.Default));
        }

        [Fact]
        public void 記載したキーだけを上書きし他は既定値のまま()
        {
            var result = SkillParameterFiles.Parse("""{ "forwardShiftX": 0.9, "passMaxDistance": 10 }""", TacticsParameters.Default);

            result.ForwardShiftX.ShouldBe(0.9);
            result.PassMaxDistance.ShouldBe(10.0);
            result.ShouldBe(TacticsParameters.Default with { ForwardShiftX = 0.9, PassMaxDistance = 10.0 });
        }
    }

    public class 不正な値の拒否
    {
        [Fact]
        public void 未知のキーはエラーになる()
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse("""{ "bogus": 1 }""", TacticsParameters.Default))
                .Message.ShouldContain("bogus");
        }

        [Theory]
        [InlineData("\"fallenPenalty\": \"x\"")]
        [InlineData("\"fallenPenalty\": null")]
        [InlineData("\"fallenPenalty\": 1e999")]
        public void 数値以外や非有限値はエラーになる(string entry)
        {
            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse("{ " + entry + " }", TacticsParameters.Default));
        }

        [Theory]
        [InlineData("defenderBaseXOffset", -3.1)]
        [InlineData("supporterBaseXOffset", 3.1)]
        [InlineData("forwardBaseXOffset", 3.1)]
        [InlineData("defenderShiftX", -0.1)]
        [InlineData("defenderShiftY", 1.1)]
        [InlineData("supporterShiftX", 1.3)]
        [InlineData("supporterShiftY", -0.1)]
        [InlineData("forwardShiftX", 1.3)]
        [InlineData("forwardShiftY", 1.1)]
        [InlineData("goalkeeperShiftY", 0.6)]
        [InlineData("fallenPenalty", 10.1)]
        [InlineData("fallenPenalty", -0.1)]
        [InlineData("laneBlockRadius", 0.1)]
        [InlineData("laneBlockRadius", 2.6)]
        [InlineData("shotBlockCheckDistance", 0.9)]
        [InlineData("shotBlockCheckDistance", 12.1)]
        [InlineData("passMinDistance", 0.4)]
        [InlineData("passMinDistance", 5.1)]
        [InlineData("passMaxDistance", 2.9)]
        [InlineData("passMaxDistance", 15.1)]
        [InlineData("passMinAdvance", -2.1)]
        [InlineData("passMinAdvance", 5.1)]
        [InlineData("shootMaxDistance", 1.9)]
        [InlineData("shootMaxDistance", 20.1)]
        [InlineData("dribbleLookAhead", 0.4)]
        [InlineData("dribbleLookAhead", 6.1)]
        public void 範囲外の値はエラーになる(string key, double value)
        {
            var json = string.Create(CultureInfo.InvariantCulture, $$"""{ "{{key}}": {{value}} }""");

            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse(json, TacticsParameters.Default))
                .Message.ShouldContain(key);
        }

        [Theory]
        [InlineData(4.0, 4.0)]
        [InlineData(5.0, 4.0)]
        public void パスの最短距離が最長距離以上ならエラーになる(double min, double max)
        {
            var json = string.Create(CultureInfo.InvariantCulture, $$"""{ "passMinDistance": {{min}}, "passMaxDistance": {{max}} }""");

            Should.Throw<SkillParameterException>(() => SkillParameterFiles.Parse(json, TacticsParameters.Default))
                .Message.ShouldContain("passMinDistance");
        }
    }

    public class フォーメーションへの反映
    {
        [Fact]
        public void 戦術を省略した結果は既定の戦術を渡した結果と一致する()
        {
            var ball = new Vector2(3f, -2f);

            Formation.ComputeSlots(ball).ShouldBe(Formation.ComputeSlots(ball, TacticsParameters.Default));
        }

        [Fact]
        public void 役割ごとの基準xオフセットを枠の位置へ加える()
        {
            var tactics = new TacticsParameters { DefenderBaseXOffset = 1.0, SupporterBaseXOffset = -0.5, ForwardBaseXOffset = 2.0 };
            var baseline = Formation.ComputeSlots(Vector2.Zero);

            var slots = Formation.ComputeSlots(Vector2.Zero, tactics);

            slots[0].Position.ShouldBe(baseline[0].Position);
            slots[2].Position.X.ShouldBe(baseline[2].Position.X + 1.0f, 1e-4f);
            slots[6].Position.X.ShouldBe(baseline[6].Position.X - 0.5f, 1e-4f);
            slots[9].Position.X.ShouldBe(baseline[9].Position.X + 2.0f, 1e-4f);
            slots[9].Position.Y.ShouldBe(baseline[9].Position.Y, 1e-4f);
        }

        [Fact]
        public void 役割ごとの追従比率でボール位置に応じてずらす()
        {
            var tactics = new TacticsParameters { DefenderShiftX = 1.0, DefenderShiftY = 0.0, ForwardShiftX = 0.0, ForwardShiftY = 1.0 };
            var ball = new Vector2(2f, 1f);
            var origin = Formation.ComputeSlots(Vector2.Zero, tactics);

            var slots = Formation.ComputeSlots(ball, tactics);

            slots[2].Position.X.ShouldBe(origin[2].Position.X + 2f, 1e-4f);
            slots[2].Position.Y.ShouldBe(origin[2].Position.Y, 1e-4f);
            slots[9].Position.X.ShouldBe(origin[9].Position.X, 1e-4f);
            slots[9].Position.Y.ShouldBe(origin[9].Position.Y + 1f, 1e-4f);
        }

        [Fact]
        public void GKの追従比率をボールのyに掛ける()
        {
            var slots = Formation.ComputeSlots(new Vector2(0f, 6f), new TacticsParameters { GoalkeeperShiftY = 0.1 });
            var wide = Formation.ComputeSlots(new Vector2(0f, 6f), new TacticsParameters { GoalkeeperShiftY = 0.0 });

            slots[0].Position.Y.ShouldBe(0.6f, 1e-4f);
            wide[0].Position.Y.ShouldBe(0f, 1e-4f);
        }

        [Fact]
        public void オフセットが大きくてもフィールド内にクランプする()
        {
            var tactics = new TacticsParameters { ForwardBaseXOffset = 3.0, ForwardShiftX = 1.2 };

            var slots = Formation.ComputeSlots(new Vector2(14f, 9f), tactics);

            slots.ShouldAllBe(s => s.Position.X <= 15f - (float)Formation.FieldMargin && Math.Abs(s.Position.Y) <= 10f - (float)Formation.FieldMargin);
        }
    }

    public class ロール割り当てへの反映
    {
        [Fact]
        public void 転倒ペナルティを大きくすると近い転倒中の選手よりも遠い直立中の選手がチェイサーになる()
        {
            TeamPlayer[] team =
            [
                new(2, new Vector2(-1f, 0f), true),
                new(3, new Vector2(-5f, 0f), false),
            ];
            var ball = new Vector2(0f, 0f);

            RoleAssignment.Assign(team, ball, new TacticsParameters { FallenPenalty = 0.0 }).ChaserUnum.ShouldBe(2);
            RoleAssignment.Assign(team, ball, new TacticsParameters { FallenPenalty = 10.0 }).ChaserUnum.ShouldBe(3);
            RoleAssignment.Assign(team, ball).ChaserUnum.ShouldBe(2); // 既定（3 m）では 1 + 3 < 5
        }

        [Fact]
        public void フォーメーションの変更を割り当て先の目標位置に反映する()
        {
            TeamPlayer[] team = [new(2, new Vector2(-5f, 0f), false), new(3, new Vector2(-8f, 0f), false)];
            var ball = new Vector2(5f, 0f);
            var tactics = new TacticsParameters { SupporterBaseXOffset = -1.0, ForwardBaseXOffset = -1.0 };

            var baseline = RoleAssignment.Assign(team, ball);
            var shifted = RoleAssignment.Assign(team, ball, tactics);

            shifted.Slots[6].Position.X.ShouldBe(baseline.Slots[6].Position.X - 1f, 1e-4f);
            shifted.Slots[9].Position.X.ShouldBe(baseline.Slots[9].Position.X - 1f, 1e-4f);
            shifted.For(3).ShouldNotBeNull().Target.ShouldNotBe(baseline.For(3)!.Value.Target);
        }
    }

    public class 意思決定器への反映
    {
        /// <summary>ボール (0, 0) の正面 (2, 0) に相手、前方 (3, 3) に直立中の味方 #9 がいる場面。</summary>
        private static WorldModel PassScene()
        {
            var body = new BodyModel(RobotType.Nao());
            var frame = Parse("(HJ (n hj1) (ax 0))(HJ (n hj2) (ax 0))(ACC (n torso) (a 0 0 9.81))");
            for (var i = 0; i < 20; i++)
            {
                body.Update(frame);
            }
            var world = new WorldModel(teamName: "FC-neko3cs");
            world.Update(Parse("(time (now 10))(GS (unum 2) (team left) (t 100) (pm PlayOn))"), body);
            world.ResetPose(-2.0, 0.0, 0.0, 0.4);
            var pol = PolarCoord.FromCartesian(new Vector3(4f, 0f, -0.16f));
            var see = string.Create(CultureInfo.InvariantCulture, $"(See (P (team Enemy) (id 5) (head (pol {pol.Distance} {pol.HorizontalDeg} {pol.VerticalDeg}))))");
            var mateMsg = TeamComm.Encode(new TeamMessage(9, new Vector2(3f, 3f), false, Vector2.Zero));
            world.Update(Parse($"(time (now 10.02)){see}(hear FC-neko3cs 10.02 45 {mateMsg})"), body);
            return world;
        }

        [Fact]
        public void 既定の戦術ではパスを選ぶ()
        {
            var (_, isPass) = SoccerDecisionMaker.SelectKickTarget(PassScene(), Vector2.Zero, 2, TacticsParameters.Default);

            isPass.ShouldBeTrue();
        }

        [Fact]
        public void パスの最短距離を受け手より遠くするとシュートを選ぶ()
        {
            var (target, isPass) = SoccerDecisionMaker.SelectKickTarget(PassScene(), Vector2.Zero, 2, new TacticsParameters { PassMinDistance = 5.0 });

            isPass.ShouldBeFalse();
            target.ShouldBe(SoccerDecisionMaker.OpponentGoal);
        }

        [Fact]
        public void 受け手に必要な前進距離を大きくするとシュートを選ぶ()
        {
            var (_, isPass) = SoccerDecisionMaker.SelectKickTarget(PassScene(), Vector2.Zero, 2, new TacticsParameters { PassMinAdvance = 4.0 });

            isPass.ShouldBeFalse();
        }

        [Fact]
        public void シュート進路の遮断判定距離を短くすると相手に塞がれていてもシュートを選ぶ()
        {
            var (target, isPass) = SoccerDecisionMaker.SelectKickTarget(PassScene(), Vector2.Zero, 2, new TacticsParameters { ShotBlockCheckDistance = 1.0 });

            isPass.ShouldBeFalse();
            target.ShouldBe(SoccerDecisionMaker.OpponentGoal);
        }

        [Fact]
        public void シュートの射程を広げると遠くからでもシュートを選ぶ()
        {
            List<Vector2> opponents = [];
            var ball = new Vector2(2f, 0f); // 相手ゴールまで 13 m

            BallActionSelector.SelectShotTarget(ball, opponents, TacticsParameters.Default).ShouldBeNull();
            BallActionSelector.SelectShotTarget(ball, opponents, new TacticsParameters { ShootMaxDistance = 14.0 }).ShouldBe(SoccerDecisionMaker.OpponentGoal);
        }

        [Fact]
        public void ドリブルの先読み距離を縮めると遠い相手を無視して正面へ運ぶ()
        {
            List<Vector2> opponents = [new Vector2(1.8f, 0f)];

            BallActionSelector.SelectDribbleTarget(Vector2.Zero, opponents, TacticsParameters.Default).ShouldNotBe(SoccerDecisionMaker.OpponentGoal);
            BallActionSelector.SelectDribbleTarget(Vector2.Zero, opponents, new TacticsParameters { DribbleLookAhead = 1.0 }).ShouldBe(SoccerDecisionMaker.OpponentGoal);
        }

        [Fact]
        public void 進路遮断の半径を広げると線分から離れた障害物も塞ぐとみなす()
        {
            Vector2[] obstacles = [new Vector2(2f, 1.2f)];
            var from = Vector2.Zero;
            var to = new Vector2(4f, 0f);

            SoccerDecisionMaker.IsLaneBlocked(from, to, obstacles).ShouldBeFalse();
            SoccerDecisionMaker.IsLaneBlocked(from, to, obstacles, 1.5).ShouldBeTrue();
        }

        [Fact]
        public void コンストラクタで渡した戦術をロール割り当てに使う()
        {
            var body = new BodyModel(RobotType.Nao());
            var frame = Parse("(HJ (n hj1) (ax 0))(HJ (n hj2) (ax 0))(ACC (n torso) (a 0 0 9.81))");
            for (var i = 0; i < 20; i++)
            {
                body.Update(frame);
            }
            var world = PassScene();
            var defaultMaker = new SoccerDecisionMaker(RobotType.Nao(), unum: 2);
            var tunedMaker = new SoccerDecisionMaker(RobotType.Nao(), unum: 2, tactics: new TacticsParameters { ForwardBaseXOffset = -2.0, SupporterBaseXOffset = -2.0 });

            defaultMaker.SelectSkill(world, body);
            tunedMaker.SelectSkill(world, body);

            defaultMaker.LastAssignment.ShouldNotBeNull();
            tunedMaker.LastAssignment.ShouldNotBeNull();
            tunedMaker.LastAssignment!.Slots[9].Position.X
                .ShouldBeLessThan(defaultMaker.LastAssignment!.Slots[9].Position.X);
        }
    }
}
