using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>スキル実行（アーキテクチャ §3）: 割り込み不可のスキルを守り、切り替え時にリセットする。</summary>
public static class SkillExecutorTests
{
    public class 割り込み可否に従ってスキルを切り替える
    {
        [Fact]
        public void 割り込み不可のスキルは完了まで保持し切り替えた新しいスキルだけをリセットする()
        {
            var executor = new SkillExecutor();
            var world = new WorldModel();
            var body = new BodyModel(RobotType.Nao());
            var locked = new StubSkill("Locked", interruptible: false);
            var next = new StubSkill("Next", interruptible: true);

            executor.Execute(locked, world, body);
            locked.ResetCount.ShouldBe(1);

            executor.Execute(next, world, body);
            executor.Current.ShouldBeSameAs(locked);
            next.ResetCount.ShouldBe(0);

            locked.Finished = true;
            executor.Execute(next, world, body);
            executor.Current.ShouldBeSameAs(next);
            next.ResetCount.ShouldBe(1);
        }

        [Fact]
        public void リセットすると割り込み不可のスキルの実行中でも直ちに手放す()
        {
            var executor = new SkillExecutor();
            var world = new WorldModel();
            var body = new BodyModel(RobotType.Nao());
            var locked = new StubSkill("Locked", interruptible: false);
            var next = new StubSkill("Next", interruptible: true);
            executor.Execute(locked, world, body);

            executor.Reset();
            executor.Current.ShouldBeNull();
            executor.Execute(next, world, body);

            executor.Current.ShouldBeSameAs(next);
        }
    }

    public class 起き上がり動作の完了と再実行を管理する
    {
        [Fact]
        public void 途中で直立と判定されても完了まで続け完了後もまだ転倒していれば最初からやり直す()
        {
            var decision = new BasicDecisionMaker(RobotType.Nao());
            var executor = new SkillExecutor();
            var fallen = FallenBackBody();
            var upright = UprightBody();
            var world = World(0.0);

            executor.Execute(decision.SelectSkill(world, fallen), world, fallen);
            executor.Current.ShouldBeSameAs(decision.GetUpBack);

            // 動作の途中で直立と判定され Wave が選ばれても、起き上がりは続ける。
            executor.Execute(decision.SelectSkill(Update(world, 0.5), upright), world, upright);
            executor.Current.ShouldBeSameAs(decision.GetUpBack);

            // 転倒したまま最後まで再生する。
            for (var t = 0.52; !decision.GetUpBack.IsFinished(); t += 0.02)
            {
                t.ShouldBeLessThan(10.0, "get-up never finished");
                executor.Execute(decision.SelectSkill(Update(world, t), fallen), world, fallen);
            }

            // まだ転倒しているので再び選ばれ、最初からやり直す。
            executor.Execute(decision.SelectSkill(Update(world, 20.0), fallen), world, fallen);
            executor.Current.ShouldBeSameAs(decision.GetUpBack);
            decision.GetUpBack.IsFinished().ShouldBeFalse();
            ((KeyframeSkill)decision.GetUpBack).SlotIndex.ShouldBe(0);
        }
    }

    /// <summary>割り込み可否・完了状態・リセット回数を制御・観測できるテスト用スキルスタブ。</summary>
    private sealed class StubSkill(string name, bool interruptible) : ISkill
    {
        /// <inheritdoc />
        public string Name => name;

        /// <inheritdoc />
        public bool Interruptible => interruptible;

        /// <summary><see cref="IsFinished"/> が返す完了フラグ。</summary>
        public bool Finished { get; set; }

        /// <summary><see cref="Reset"/> が呼ばれた累計回数。</summary>
        public int ResetCount { get; private set; }

        /// <inheritdoc />
        public bool IsReady(WorldModel world, BodyModel body) => true;

        /// <inheritdoc />
        public JointTargets Execute(WorldModel world, BodyModel body) => [];

        /// <inheritdoc />
        public bool IsFinished() => Finished;

        /// <inheritdoc />
        public void Reset() => ResetCount++;
    }
}
