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
}
