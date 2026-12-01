using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>キーフレーム動作再生（F-09）: 時間と目標関節角の表を線形補間して再生する。</summary>
public static class KeyframeSkillTests
{
    /// <summary>補間・スロット遷移検証用の 2 スロット構成キーフレームスキルを生成する。</summary>
    private static KeyframeSkill TwoSlotSkill() => new(
        "Test",
        [
            new KeyframeSlot(0.1, new Dictionary<string, double> { ["hj1"] = 10.0, ["hj2"] = 20.0 }),
            new KeyframeSlot(0.2, new Dictionary<string, double> { ["hj1"] = -10.0 }),
        ]);

    public class 割り込み不可スキルとして振る舞う
    {
        [Fact]
        public void 起き上がりなどの定型動作は割り込み不可と答える() =>
            TwoSlotSkill().Interruptible.ShouldBeFalse();
    }

    public class スロット内の目標角度を線形補間する
    {
        [Fact]
        public void 最初のスロットは現在角度から1制御ステップ先の進み具合で補間し既定ゲインを付ける()
        {
            var skill = TwoSlotSkill();
            var body = new BodyModel(RobotType.Nao());
            body.Update(Parse("(HJ (n hj1) (ax 0))(HJ (n hj2) (ax 0))"));
            var world = World(1.0);
            skill.Reset();

            // スロット 0（0.1 s）: 1 ステップ先で評価するので進み具合は (0 + 0.02) / 0.1 = 0.2。
            var t0 = skill.Execute(world, body);
            t0["hj1"].ShouldBe(2.0, 1e-9);
            t0["hj2"].ShouldBe(4.0, 1e-9);
            t0.Gain.ShouldBe(KeyframeSkill.DefaultGain);

            var t1 = skill.Execute(Update(world, 1.04), body);
            t1["hj1"].ShouldBe(6.0, 1e-9); // (0.04 + 0.02) / 0.1 = 0.6
            skill.IsFinished().ShouldBeFalse();

            // スロット境界: スロット 1 はスロット 0 の目標から始まり、記載の無い hj2 は直前の目標を保つ。
            var t2 = skill.Execute(Update(world, 1.10), body);
            skill.SlotIndex.ShouldBe(1);
            t2["hj1"].ShouldBe(10.0 + (-20.0 * 0.1), 1e-9); // (0 + 0.02) / 0.2 = 0.1
            t2["hj2"].ShouldBe(20.0, 1e-9);
            skill.IsFinished().ShouldBeFalse();
        }
    }

    public class 経過時間に応じて次のスロットへ進める
    {
        [Fact]
        public void 遅れてフレームが届いても1サイクルに進めるスロットは1つまでで飛ばさない()
        {
            var skill = new KeyframeSkill(
                "Short",
                [
                    new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 10.0 }),
                    new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 20.0 }),
                    new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 30.0 }),
                ]);
            var body = new BodyModel(RobotType.Nao());
            var world = World(0.0);

            skill.Execute(world, body)["hj1"].ShouldBe(10.0, 1e-9);
            skill.Execute(Update(world, 1.0), body)["hj1"].ShouldBe(20.0, 1e-9);
            skill.IsFinished().ShouldBeFalse();
            skill.Execute(Update(world, 2.0), body)["hj1"].ShouldBe(30.0, 1e-9);
            skill.IsFinished().ShouldBeTrue();
        }

        [Fact]
        public void サーバー時刻の差が浮動小数点誤差でスロット長をわずかに下回ってもスロットを進める()
        {
            var skill = new KeyframeSkill("TwoStep",
            [
                new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 10.0 }),
                new KeyframeSlot(0.02, new Dictionary<string, double> { ["hj1"] = 20.0 }),
            ]);
            var body = new BodyModel(RobotType.Nao());
            body.Update(Parse("(HJ (n hj1) (ax 0))"));
            var world = World(12.32);

            var first = skill.Execute(world, body);
            first["hj1"].ShouldBe(10.0, 1e-9);
            skill.SlotIndex.ShouldBe(0);

            // IEEE-754 の double では 12.34 - 12.32 = 0.019999999999999574 だが、スロット 1 へ進まなければならない。
            var second = skill.Execute(Update(world, 12.34), body);
            skill.SlotIndex.ShouldBe(1);
            second["hj1"].ShouldBe(20.0, 1e-9);
            skill.IsFinished().ShouldBeTrue();
        }
    }

    public class 最後のスロット完了で終了状態にする
    {
        [Fact]
        public void 最終ステップで完了となりその後は最終姿勢を保ち続ける()
        {
            var skill = TwoSlotSkill();
            var body = new BodyModel(RobotType.Nao());
            var world = World(0.0);

            skill.Execute(world, body);
            skill.Execute(Update(world, 0.1), body); // スロット 1 に入る
            skill.IsFinished().ShouldBeFalse();
            var last = skill.Execute(Update(world, 0.28), body); // (0.18 + 0.02) / 0.2 = 1
            skill.IsFinished().ShouldBeTrue();
            last["hj1"].ShouldBe(-10.0, 1e-9);

            var hold = skill.Execute(Update(world, 1.0), body);
            skill.IsFinished().ShouldBeTrue();
            hold["hj1"].ShouldBe(-10.0, 1e-9);
            hold["hj2"].ShouldBe(20.0, 1e-9);
        }
    }

    public class リセットで再生状態を先頭に戻す
    {
        [Fact]
        public void 完了状態を解除しその時点の現在角度から最初のスロットをやり直す()
        {
            var skill = TwoSlotSkill();
            var body = new BodyModel(RobotType.Nao());
            var world = World(0.0);
            skill.Execute(world, body);
            skill.Execute(Update(world, 0.1), body);
            skill.Execute(Update(world, 0.3), body);
            skill.IsFinished().ShouldBeTrue();

            skill.Reset();
            skill.IsFinished().ShouldBeFalse();
            skill.SlotIndex.ShouldBe(0);
            body.Update(Parse("(HJ (n hj1) (ax 5))"));
            var restarted = skill.Execute(Update(world, 5.0), body);
            restarted["hj1"].ShouldBe(5.0 + (10.0 - 5.0) * 0.2, 1e-9);
        }
    }

    public class 不正な動作表を拒否する
    {
        [Theory]
        [InlineData(0.0)]
        [InlineData(-0.1)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void 正の有限値でないスロット長はArgumentOutOfRangeExceptionで拒否する(double duration) =>
            Should.Throw<ArgumentOutOfRangeException>(() => new KeyframeSlot(duration, new Dictionary<string, double>()));

        [Fact]
        public void 有限でない目標角度はArgumentExceptionで拒否する() =>
            Should.Throw<ArgumentException>(() => new KeyframeSlot(0.1, new Dictionary<string, double> { ["hj1"] = double.NaN }))
                .ShouldBeOfType<ArgumentException>();

        [Fact]
        public void スロットが1つも無い動作はArgumentExceptionで拒否する() =>
            Should.Throw<ArgumentException>(() => new KeyframeSkill("Empty", [])).ShouldBeOfType<ArgumentException>();
    }
}
