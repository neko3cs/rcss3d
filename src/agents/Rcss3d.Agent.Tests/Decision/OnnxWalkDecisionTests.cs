using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using Rcss3d.Agent.Tests.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Decision;

/// <summary><c>--walk-onnx</c> の差し込み: <see cref="SkillTuning.WalkOverride"/> が IK 歩行の代わりに選ばれ、未指定なら従来どおりの <see cref="WalkSkill"/>。</summary>
public static class OnnxWalkDecisionTests
{
    public class 歩行スキルの差し替え
    {
        [Fact]
        public void 基本の意思決定器は指令付きでONNX歩行を直立中に選び指令を渡す()
        {
            using var onnx = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));
            var command = new WalkCommand(0.6, 0.0, -0.4);
            var decision = new BasicDecisionMaker(RobotType.Nao(), walkCommand: command, tuning: new SkillTuning(WalkOverride: onnx));

            decision.Walk.ShouldBeSameAs(onnx);
            onnx.TargetCommand.ShouldBe(command);
            decision.SelectSkill(World(10.0), UprightBody()).ShouldBeSameAs(onnx);
            decision.SelectSkill(World(10.0), FallenBackBody()).ShouldBeSameAs(decision.GetUpBack); // 起き上がりは従来どおり
        }

        [Fact]
        public void 基本の意思決定器は歩行指令がなければONNXがあっても歩行を持たない()
        {
            using var onnx = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));

            new BasicDecisionMaker(RobotType.Nao(), tuning: new SkillTuning(WalkOverride: onnx)).Walk.ShouldBeNull();
        }

        [Fact]
        public void サッカーの意思決定器は探索と移動にONNX歩行を使う()
        {
            using var onnx = OnnxWalkSkill.Load(OnnxFixtures.Path("walk_policy_const.onnx"));
            var decision = new SoccerDecisionMaker(RobotType.Nao(), tuning: new SkillTuning(WalkOverride: onnx));

            decision.Walk.ShouldBeSameAs(onnx);
        }

        [Fact]
        public void 差し替えなしなら従来どおりIK歩行スキルを使う()
        {
            new SoccerDecisionMaker(RobotType.Nao()).Walk.ShouldBeOfType<WalkSkill>();
            new BasicDecisionMaker(RobotType.Nao(), walkCommand: new WalkCommand(1, 0, 0)).Walk.ShouldBeOfType<WalkSkill>();
            SkillTuning.Default.WalkOverride.ShouldBeNull();
        }
    }
}
