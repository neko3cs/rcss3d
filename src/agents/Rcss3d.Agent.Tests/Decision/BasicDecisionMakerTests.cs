using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary>基本行動選択（F-12, 仕様 §3.1）: 立っていれば手振り（歩行指令があれば歩行）、転倒していれば向きに応じた起き上がりを選ぶ。</summary>
public static class BasicDecisionMakerTests
{
    public class 試合中の転倒方向に応じて起き上がりスキルを選択する
    {
        [Theory]
        [InlineData(0.0, -9.8, 0.3, "GetUpFront")]
        [InlineData(0.0, 9.8, 0.3, "GetUpBack")]
        [InlineData(9.8, 0.0, 0.3, "GetUpSide")]
        [InlineData(-9.8, 0.0, 0.3, "GetUpSide")]
        [InlineData(0.0, 0.0, 9.81, "Wave")]
        public void 俯せ仰向け横倒れにはそれぞれの起き上がりを直立には手振りを選ぶ(double x, double y, double z, string expected)
        {
            var decision = new BasicDecisionMaker(RobotType.Nao());

            decision.SelectSkill(World(10.0), BodyAfter(20, x, y, z)).Name.ShouldBe(expected);
        }

        [Fact]
        public void 姿勢がまだ確定していないときは手振りを選ぶ()
        {
            var decision = new BasicDecisionMaker(RobotType.Nao());

            decision.SelectSkill(World(0.0), new BodyModel(RobotType.Nao())).ShouldBeSameAs(decision.Wave);
        }
    }

    public class beam可能なプレイモードでは起き上がらず待機スキルを選択する
    {
        [Theory]
        [InlineData("BeforeKickOff")]
        [InlineData("Goal_Left")]
        [InlineData("Goal_Right")]
        public void 転倒していても起き上がらずbeamでのリセットに任せて手振りを選ぶ(string playMode)
        {
            var decision = new BasicDecisionMaker(RobotType.Nao());

            decision.SelectSkill(World(10.0, playMode), FallenBackBody()).ShouldBeSameAs(decision.Wave);
        }
    }

    public class 転倒テスト指定時に一度だけ転倒スキルを選択する
    {
        [Fact]
        public void 一度転倒するまでだけ転倒テストを選びその後は通常の選択に戻る()
        {
            var decision = new BasicDecisionMaker(RobotType.Nao(), fallTest: "back");
            var upright = UprightBody();
            var world = World(10.0, "PlayOn");

            decision.SelectSkill(world, upright).Name.ShouldBe("FallTest(back)");
            decision.SelectSkill(world, FallenBackBody()).ShouldBeSameAs(decision.GetUpBack);
            decision.SelectSkill(world, upright).ShouldBeSameAs(decision.Wave);
        }
    }

    public class 歩行指令があれば直立中は歩行スキルを選択する
    {
        [Fact]
        public void 直立中は指令を設定した歩行を選び指令がなければ歩行スキルを持たない()
        {
            var command = new WalkCommand(0.8, 0.0, -0.2);
            var decision = new BasicDecisionMaker(RobotType.Nao(), walkCommand: command);

            decision.SelectSkill(World(10.0), UprightBody()).ShouldBeSameAs(decision.Walk);
            decision.Walk!.TargetCommand.ShouldBe(command);
            new BasicDecisionMaker(RobotType.Nao()).Walk.ShouldBeNull();
        }

        [Fact]
        public void 転倒したら起き上がりを選び起き上がった後は歩行へ復帰する()
        {
            var decision = new BasicDecisionMaker(RobotType.Nao(), walkCommand: new WalkCommand(1.0, 0.0, 0.0));
            var world = World(10.0);

            decision.SelectSkill(world, UprightBody()).ShouldBeSameAs(decision.Walk);
            decision.SelectSkill(world, FallenBackBody()).ShouldBeSameAs(decision.GetUpBack);
            decision.SelectSkill(world, UprightBody()).ShouldBeSameAs(decision.Walk);
        }

        [Fact]
        public void beam可能なプレイモードや姿勢が未確定のときは歩かず手振りを選ぶ()
        {
            var decision = new BasicDecisionMaker(RobotType.Nao(), walkCommand: new WalkCommand(1.0, 0.0, 0.0));

            decision.SelectSkill(World(10.0, "BeforeKickOff"), UprightBody()).ShouldBeSameAs(decision.Wave);
            decision.SelectSkill(World(10.0), new BodyModel(RobotType.Nao())).ShouldBeSameAs(decision.Wave);
        }
    }

    public class キック試験指定時は直立が続いたら一度だけ蹴る
    {
        /// <summary>キック試験の意思決定器（基本キック）。</summary>
        private static BasicDecisionMaker KickTestDecision() => new(RobotType.Nao(), kickTest: KickKind.Basic);

        /// <summary>直立した状態でスキルを選び、選ばれたスキルを 1 ステップ実行する。</summary>
        private static ISkill Step(BasicDecisionMaker decision, double serverTime, BodyModel body)
        {
            var world = World(serverTime);
            var skill = decision.SelectSkill(world, body);
            skill.Execute(world, body);
            return skill;
        }

        [Fact]
        public void 待ち時間を過ぎるまでは手を振らずに中腰で立つ()
        {
            var decision = KickTestDecision();
            var upright = UprightBody();

            decision.SelectSkill(World(10.0), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(10.0 + BasicDecisionMaker.KickTestDelaySeconds - 0.02), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(5.0, "BeforeKickOff"), upright).ShouldBeSameAs(decision.Stance);
            decision.KickTest!.Name.ShouldBe("KickTest(Basic)");
        }

        [Fact]
        public void 待ち時間を過ぎたら指定の種類のキックを選ぶ()
        {
            var decision = new BasicDecisionMaker(RobotType.Nao(), kickTest: KickKind.PowerShot);
            var upright = UprightBody();

            decision.SelectSkill(World(10.0), upright);
            var kick = decision.SelectSkill(World(10.0 + BasicDecisionMaker.KickTestDelaySeconds), upright);

            kick.ShouldBeSameAs(decision.KickTest);
            var expected = KickMotions.PowerShot(0);
            var slots = ((KeyframeSkill)kick).Slots;
            slots.Select(slot => slot.Duration).ShouldBe(expected.Select(slot => slot.Duration));
            for (var i = 0; i < expected.Count; i++)
            {
                slots[i].Targets.ShouldBe(expected[i].Targets, ignoreOrder: true);
            }
        }

        [Fact]
        public void 蹴り終えるまでキックを選び続け蹴り終えた後は二度と蹴らない()
        {
            var decision = KickTestDecision();
            var upright = UprightBody();
            var t = 10.0;
            Step(decision, t, upright);
            t += BasicDecisionMaker.KickTestDelaySeconds;

            var steps = 0;
            while (!decision.KickTest!.IsFinished())
            {
                Step(decision, t, upright).ShouldBeSameAs(decision.KickTest);
                t += KeyframeSkill.StepTime;
                (++steps).ShouldBeLessThan(500);
            }

            for (var i = 0; i < 200; i++, t += KeyframeSkill.StepTime)
            {
                decision.SelectSkill(World(t), upright).ShouldBeSameAs(decision.Stance);
            }
        }

        [Fact]
        public void 蹴る前に倒れたら起き上がり直立の待ち時間を数え直す()
        {
            var decision = KickTestDecision();
            var upright = UprightBody();

            decision.SelectSkill(World(10.0), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(11.0), FallenBackBody()).ShouldBeSameAs(decision.GetUpBack);
            decision.SelectSkill(World(12.0), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(12.0 + BasicDecisionMaker.KickTestDelaySeconds - 0.02), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(12.0 + BasicDecisionMaker.KickTestDelaySeconds), upright).ShouldBeSameAs(decision.KickTest);
        }

        [Fact]
        public void サーバー時刻が巻き戻ったら直立の待ち時間を数え直す()
        {
            var decision = KickTestDecision();
            var upright = UprightBody();

            decision.SelectSkill(World(15.0), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(0.0), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(BasicDecisionMaker.KickTestDelaySeconds - 0.02), upright).ShouldBeSameAs(decision.Stance);
            decision.SelectSkill(World(BasicDecisionMaker.KickTestDelaySeconds), upright).ShouldBeSameAs(decision.KickTest);
        }

        [Fact]
        public void キック試験を指定しなければキックと中腰のスキルを持たない()
        {
            var decision = new BasicDecisionMaker(RobotType.Nao());

            decision.KickTest.ShouldBeNull();
            decision.Stance.ShouldBeNull();
        }
    }
}
