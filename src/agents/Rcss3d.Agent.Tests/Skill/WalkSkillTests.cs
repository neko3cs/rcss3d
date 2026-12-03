using System.Numerics;
using Rcss3d.Agent.Model;
using Rcss3d.Agent.Skill;
using static Rcss3d.Agent.Tests.TestFrames;

namespace Rcss3d.Agent.Tests.Skill;

/// <summary>解析的 IK 全方位歩行（F-11）: 歩行指令の正規化、タイプ別パラメータ、位相に応じた足首軌道と関節角の生成。</summary>
public static class WalkSkillTests
{
    /// <summary>サーバーの制御周期（s、50 Hz）。</summary>
    private const double Dt = 0.02;

    /// <summary>1 サイクル実行した直後の歩行スキルの状態と出力。</summary>
    /// <param name="Time">サーバー時刻（s）。</param>
    /// <param name="StepIndex">ステップ番号。</param>
    /// <param name="SwingLeg">遊脚（起動中は <c>null</c>）。</param>
    /// <param name="Left">左足の目標。</param>
    /// <param name="Right">右足の目標。</param>
    /// <param name="Command">ランプ後の実指令。</param>
    /// <param name="GaitScale">足踏みの強さ。</param>
    /// <param name="Targets">出力した目標角。</param>
    private sealed record Snapshot(
        double Time,
        long StepIndex,
        LegSide? SwingLeg,
        WalkFootTarget Left,
        WalkFootTarget Right,
        WalkCommand Command,
        double GaitScale,
        JointTargets Targets);

    /// <summary><paramref name="start"/> から <paramref name="seconds"/> 秒間、50 Hz で歩行スキルを実行した記録。</summary>
    private static List<Snapshot> Run(WalkSkill skill, BodyModel body, double seconds, double start = 0.0)
    {
        var snapshots = new List<Snapshot>();
        for (var i = 0; i * Dt <= seconds + 1e-9; i++)
        {
            var time = start + (i * Dt);
            var targets = skill.Execute(World(time), body);
            snapshots.Add(new Snapshot(
                time, skill.StepIndex, skill.SwingLeg, skill.LeftFoot, skill.RightFoot, skill.CurrentCommand, skill.GaitScale, targets));
        }
        return snapshots;
    }

    /// <summary>指令 <paramref name="command"/> で十分に加速しきるまで（4 秒）歩かせたタイプ 0 の記録。</summary>
    private static (WalkSkill Skill, List<Snapshot> Snapshots) WalkSteadily(WalkCommand command)
    {
        var skill = new WalkSkill(RobotType.Nao()) { TargetCommand = command };
        return (skill, Run(skill, UprightBody(), 4.0));
    }

    /// <summary>実指令が目標に達した後で、<paramref name="swing"/> が遊脚の最後の完全なステップの最初と最後の記録。</summary>
    private static (Snapshot First, Snapshot Last) SteadyStep(List<Snapshot> snapshots, WalkCommand command, LegSide swing)
    {
        var step = snapshots
            .Where(s => s.SwingLeg == swing && s.Command == command)
            .GroupBy(s => s.StepIndex)
            .Where(g => g.Count() >= 10)
            .Last()
            .ToList();
        return (step[0], step[^1]);
    }

    /// <summary>ステップ番号ごとの最初の記録（ステップ開始時に決まる実指令・足踏みの強さの推移を見る）。</summary>
    private static List<Snapshot> FirstOfEachStep(IEnumerable<Snapshot> snapshots) =>
        [.. snapshots.Where(s => s.SwingLeg is not null).GroupBy(s => s.StepIndex).Select(g => g.First())];

    public class 歩行指令を正規化する
    {
        [Fact]
        public void 停止指令はすべての成分が0である()
        {
            WalkCommand.Stop.ShouldBe(new WalkCommand(0.0, 0.0, 0.0));
            WalkCommand.Stop.IsStop.ShouldBeTrue();
            new WalkCommand(0.1, 0.0, 0.0).IsStop.ShouldBeFalse();
        }

        [Fact]
        public void 非有限値は0に置き換え範囲外の値はマイナス1から1にクランプする()
        {
            new WalkCommand(double.NaN, double.PositiveInfinity, double.NegativeInfinity).Normalize().ShouldBe(WalkCommand.Stop);
            new WalkCommand(2.0, -3.0, 0.5).Normalize().ShouldBe(new WalkCommand(1.0, -1.0, 0.5));
        }

        [Fact]
        public void 歩行スキルの目標指令は設定時に正規化される()
        {
            var skill = new WalkSkill(RobotType.Nao()) { TargetCommand = new WalkCommand(5.0, double.NaN, -0.25) };

            skill.TargetCommand.ShouldBe(new WalkCommand(1.0, 0.0, -0.25));
        }

        [Fact]
        public void 目標へ近づける量は成分ごとに上限で制限する()
        {
            new WalkCommand(0.0, 0.5, 0.0).MoveTowards(new WalkCommand(1.0, 0.4, -1.0), 0.2)
                .ShouldBe(new WalkCommand(0.2, 0.4, -0.2));
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(-0.2)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void 変化量の上限が0以下または非有限なら指令を変えない(double maxDelta)
        {
            var current = new WalkCommand(0.4, -0.2, 0.1);

            current.MoveTowards(new WalkCommand(1.0, 1.0, -1.0), maxDelta).ShouldBe(current);
        }
    }

    public class ロボットタイプごとに歩行パラメータを決める
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 中腰の基準姿勢は左右とも逆運動学で厳密に解け膝を曲げた有限の角度になる(int typeId)
        {
            var type = RobotType.Nao(typeId);
            var p = WalkParameters.ForRobotType(typeId);

            foreach (var side in Enum.GetValues<LegSide>())
            {
                var y = side == LegSide.Left ? p.FootYOffset : -p.FootYOffset;
                var ankle = new Vector3((float)(type.Links.TorsoToHipX + p.FootXOffset), (float)y, (float)p.StanceAnkleZ);

                var ik = Kinematics.SolveLegIK(type, side, ankle, 0.0, p.FootPitchDeg);

                ik.IsExact.ShouldBeTrue();
                ik.Angles.Values.ShouldAllBe(a => double.IsFinite(a));
                ik.Angles[Kinematics.LegJoints(side)[3]].ShouldBeLessThan(-30.0);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void 足幅は股関節幅以上でステップ周期と遊脚高さと横揺れは安定歩行の目安に収まる(int typeId)
        {
            var links = RobotType.Nao(typeId).Links;
            var p = WalkParameters.ForRobotType(typeId);

            p.FootYOffset.ShouldBeGreaterThanOrEqualTo(links.HipOffsetY);
            p.StepPeriod.ShouldBeInRange(0.26, 0.32);
            p.StepHeight.ShouldBeInRange(0.02, 0.04);
            p.SwayAmplitude.ShouldBeInRange(0.02, 0.04);
            p.MaxStepX.ShouldBeGreaterThan(0.0);
            p.MaxStepY.ShouldBeGreaterThan(0.0);
            p.MaxTurnDeg.ShouldBeGreaterThan(0.0);
            p.Gain.ShouldBeGreaterThan(0.0);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(5)]
        public void 範囲外のタイプ番号はArgumentOutOfRangeExceptionで拒否する(int typeId) =>
            Should.Throw<ArgumentOutOfRangeException>(() => WalkParameters.ForRobotType(typeId));

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(0.0)]
        [InlineData(-0.3)]
        public void ステップ周期が非有限または0以下の歩行スキルはArgumentOutOfRangeExceptionで拒否する(double stepPeriod) =>
            Should.Throw<ArgumentOutOfRangeException>(() =>
                new WalkSkill(WalkParameters.ForRobotType(0) with { StepPeriod = stepPeriod }));

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(-0.1)]
        public void 起動時間が非有限または負の歩行スキルはArgumentOutOfRangeExceptionで拒否する(double startupDuration) =>
            Should.Throw<ArgumentOutOfRangeException>(() =>
                new WalkSkill(WalkParameters.ForRobotType(0) with { StartupDuration = startupDuration }));
    }

    public class 起動時に中腰の基準姿勢へ滑らかに移行する
    {
        [Fact]
        public void 起動中は足踏みせず足首を伸展姿勢から基準高さまで単調に引き上げる()
        {
            var skill = new WalkSkill(RobotType.Nao()) { TargetCommand = new WalkCommand(1.0, 0.0, 0.0) };
            var p = skill.Parameters;

            var startup = Run(skill, UprightBody(), p.StartupDuration - Dt);

            startup.ShouldAllBe(s => s.SwingLeg == null && s.Left.Ankle.Z == s.Right.Ankle.Z);
            startup[0].Left.Ankle.Z.ShouldBeLessThan((float)p.StanceAnkleZ - 0.02f);
            for (var i = 1; i < startup.Count; i++)
            {
                startup[i].Left.Ankle.Z.ShouldBeGreaterThanOrEqualTo(startup[i - 1].Left.Ankle.Z);
            }
            skill.Execute(World(p.StartupDuration), UprightBody());
            skill.SwingLeg.ShouldNotBeNull();
            skill.LeftFoot.Ankle.Z.ShouldBe((float)p.StanceAnkleZ, 1e-6f);
        }
    }

    public class 歩行位相に応じて左右交互に遊脚を持ち上げる
    {
        [Fact]
        public void 片足が持ち上がっている間は反対の足が支持高さにありステップごとに遊脚が入れ替わる()
        {
            var (skill, snapshots) = WalkSteadily(new WalkCommand(0.5, 0.0, 0.0));
            var stance = (float)skill.Parameters.StanceAnkleZ;
            var walking = snapshots.Where(s => s.GaitScale == 1.0).ToList();

            var leftLifted = walking.Where(s => s.Left.Ankle.Z > stance + 1e-4f).ToList();
            var rightLifted = walking.Where(s => s.Right.Ankle.Z > stance + 1e-4f).ToList();
            leftLifted.ShouldNotBeEmpty();
            rightLifted.ShouldNotBeEmpty();
            leftLifted.ShouldAllBe(s => s.SwingLeg == LegSide.Left && Math.Abs(s.Right.Ankle.Z - stance) < 1e-6f);
            rightLifted.ShouldAllBe(s => s.SwingLeg == LegSide.Right && Math.Abs(s.Left.Ankle.Z - stance) < 1e-6f);
            leftLifted.Max(s => s.Left.Ankle.Z).ShouldBeGreaterThan(stance + (0.9f * (float)skill.Parameters.StepHeight));

            var steps = FirstOfEachStep(snapshots);
            for (var i = 1; i < steps.Count; i++)
            {
                steps[i].SwingLeg.ShouldNotBe(steps[i - 1].SwingLeg);
            }
        }

        [Fact]
        public void 停止指令のままなら足踏みを始めず両足とも支持高さに置く()
        {
            var skill = new WalkSkill(RobotType.Nao());
            var stance = (float)skill.Parameters.StanceAnkleZ;

            var snapshots = Run(skill, UprightBody(), 3.0).Where(s => s.SwingLeg is not null).ToList();

            snapshots.ShouldNotBeEmpty();
            snapshots.ShouldAllBe(s => s.GaitScale == 0.0 && s.Left.Ankle.Z == stance && s.Right.Ankle.Z == stance);
        }
    }

    public class 指令の向きに応じて遊脚と支持脚を動かす
    {
        [Fact]
        public void 前進では遊脚を前へ支持脚を後ろへ動かす()
        {
            var command = new WalkCommand(1.0, 0.0, 0.0);
            var (_, snapshots) = WalkSteadily(command);

            var (first, last) = SteadyStep(snapshots, command, LegSide.Left);

            last.Left.Ankle.X.ShouldBeGreaterThan(first.Left.Ankle.X);
            last.Right.Ankle.X.ShouldBeLessThan(first.Right.Ankle.X);
        }

        [Fact]
        public void 後退では遊脚を後ろへ支持脚を前へ動かす()
        {
            var command = new WalkCommand(-1.0, 0.0, 0.0);
            var (_, snapshots) = WalkSteadily(command);

            var (first, last) = SteadyStep(snapshots, command, LegSide.Right);

            last.Right.Ankle.X.ShouldBeLessThan(first.Right.Ankle.X);
            last.Left.Ankle.X.ShouldBeGreaterThan(first.Left.Ankle.X);
        }

        [Fact]
        public void 左横歩きでは左足が遊脚のステップで足幅を開き右足が遊脚のステップで閉じる()
        {
            var command = new WalkCommand(0.0, 1.0, 0.0);
            var (skill, snapshots) = WalkSteadily(command);
            var neutral = 2.0f * (float)skill.Parameters.FootYOffset;
            static float Width(Snapshot s) => s.Left.Ankle.Y - s.Right.Ankle.Y;

            var (openFirst, openLast) = SteadyStep(snapshots, command, LegSide.Left);
            var (closeFirst, closeLast) = SteadyStep(snapshots, command, LegSide.Right);

            Width(openLast).ShouldBeGreaterThan(Width(openFirst));
            Width(openLast).ShouldBeGreaterThan(neutral);
            Width(closeLast).ShouldBeLessThan(Width(closeFirst));
            snapshots.ShouldAllBe(s => s.Left.Ankle.Y - s.Right.Ankle.Y >= neutral - 1e-5f);
        }

        [Fact]
        public void 左旋回では左足が遊脚のステップで左足を左回り右足を右回りに逆位相で開く()
        {
            var command = new WalkCommand(0.0, 0.0, 1.0);
            var (skill, snapshots) = WalkSteadily(command);

            var (first, last) = SteadyStep(snapshots, command, LegSide.Left);

            first.Left.YawDeg.ShouldBe(0.0, 1e-9);
            last.Left.YawDeg.ShouldBe(skill.Parameters.MaxTurnDeg / 2.0, 1e-9);
            last.Right.YawDeg.ShouldBeLessThan(0.0);
            snapshots.ShouldAllBe(s => s.Left.YawDeg >= 0.0 && s.Right.YawDeg <= 0.0);
        }
    }

    public class 全関節に有限で可動域内の目標角を出力する
    {
        public static TheoryData<int, double, double, double> ExtremeCommands()
        {
            var data = new TheoryData<int, double, double, double>();
            for (var type = 0; type <= 4; type++)
            {
                data.Add(type, 1.0, 1.0, 1.0);
                data.Add(type, -1.0, -1.0, -1.0);
                data.Add(type, 1.0, -1.0, 1.0);
            }
            return data;
        }

        [Theory]
        [MemberData(nameof(ExtremeCommands))]
        public void 最大指令で歩いても全関節が有限で可動域内に収まり足首目標は逆運動学で厳密に解ける(
            int typeId, double forward, double sideways, double turn)
        {
            var type = RobotType.Nao(typeId);
            var skill = new WalkSkill(type) { TargetCommand = new WalkCommand(forward, sideways, turn) };
            var body = new BodyModel(type);

            foreach (var s in Run(skill, body, 5.0))
            {
                s.Targets.Count.ShouldBe(type.JointCount);
                s.Targets.Gain.ShouldBe(skill.Parameters.Gain);
                foreach (var joint in type.Joints)
                {
                    var angle = s.Targets[joint.Perceptor];
                    double.IsFinite(angle).ShouldBeTrue();
                    angle.ShouldBeInRange(joint.Min, joint.Max);
                }
                Kinematics.SolveLegIK(type, LegSide.Left, s.Left.Ankle, s.Left.YawDeg, skill.Parameters.FootPitchDeg).IsExact.ShouldBeTrue();
                Kinematics.SolveLegIK(type, LegSide.Right, s.Right.Ankle, s.Right.YawDeg, skill.Parameters.FootPitchDeg).IsExact.ShouldBeTrue();
            }
        }

        [Fact]
        public void 歩行中の首は正面に固定し腕は同じ側の足と逆位相に振る()
        {
            var (_, snapshots) = WalkSteadily(new WalkCommand(1.0, 0.0, 0.0));

            snapshots.ShouldAllBe(s => s.Targets["hj1"] == 0.0 && s.Targets["hj2"] == 0.0);
            var leftAhead = snapshots.Where(s => s.Left.Ankle.X > s.Right.Ankle.X + 0.01f).ToList();
            var rightAhead = snapshots.Where(s => s.Right.Ankle.X > s.Left.Ankle.X + 0.01f).ToList();
            leftAhead.ShouldNotBeEmpty();
            rightAhead.ShouldNotBeEmpty();
            leftAhead.ShouldAllBe(s => s.Targets["laj1"] < s.Targets["raj1"]);
            rightAhead.ShouldAllBe(s => s.Targets["raj1"] < s.Targets["laj1"]);
        }
    }

    public class 加減速ランプとリセットで急な変化を防ぐ
    {
        [Fact]
        public void 足踏みを立ち上げてから1ステップあたりの上限で加速し停止指令では減速しきってから足踏みを止める()
        {
            var skill = new WalkSkill(RobotType.Nao()) { TargetCommand = new WalkCommand(1.0, 0.0, 0.0) };
            var body = UprightBody();
            var ramp = skill.Parameters.CommandRampPerStep;

            var accel = FirstOfEachStep(Run(skill, body, 4.0));
            skill.TargetCommand = WalkCommand.Stop;
            var decel = FirstOfEachStep(Run(skill, body, 4.0, start: 4.0 + Dt));
            var steps = accel.Concat(decel).ToList();

            accel[0].Command.ShouldBe(WalkCommand.Stop);
            accel.Where(s => s.Command.Forward > 0.0).ShouldAllBe(s => s.GaitScale == 1.0);
            accel[^1].Command.Forward.ShouldBe(1.0);
            for (var i = 1; i < steps.Count; i++)
            {
                Math.Abs(steps[i].Command.Forward - steps[i - 1].Command.Forward).ShouldBeLessThanOrEqualTo(ramp + 1e-9);
            }
            decel.Where(s => s.GaitScale < 1.0).ShouldAllBe(s => s.Command.IsStop);
            decel[^1].Command.ShouldBe(WalkCommand.Stop);
            decel[^1].GaitScale.ShouldBe(0.0);
        }

        [Fact]
        public void リセットすると目標指令を保ったまま起動からやり直す()
        {
            var command = new WalkCommand(0.6, 0.0, 0.0);
            var (skill, _) = WalkSteadily(command);
            skill.CurrentCommand.ShouldBe(command);

            skill.Reset();

            skill.TargetCommand.ShouldBe(command);
            skill.CurrentCommand.ShouldBe(WalkCommand.Stop);
            skill.GaitScale.ShouldBe(0.0);
            skill.StepIndex.ShouldBe(-1L);
            skill.SwingLeg.ShouldBeNull();
            skill.CurrentCyclePhase.ShouldBe(0.0);
            skill.Execute(World(10.0), UprightBody());
            skill.SwingLeg.ShouldBeNull();
            skill.LeftFoot.Ankle.Z.ShouldBe(skill.RightFoot.Ankle.Z);
        }

        [Fact]
        public void 歩行周期の位相は起動中0で2ステップで1周し前半は右脚後半は左脚が遊脚になる()
        {
            var skill = new WalkSkill(RobotType.Nao()) { TargetCommand = new WalkCommand(1.0, 0.0, 0.0) };
            var p = skill.Parameters;
            var body = UprightBody();
            var phases = new List<double>();

            for (var i = 0; i * Dt <= p.StartupDuration + (5.5 * p.StepPeriod); i++)
            {
                skill.Execute(World(i * Dt), body);
                phases.Add(skill.CurrentCyclePhase);
                skill.CurrentCyclePhase.ShouldBeGreaterThanOrEqualTo(0.0);
                skill.CurrentCyclePhase.ShouldBeLessThan(1.0);
                if (skill.StepIndex < 0)
                {
                    skill.CurrentCyclePhase.ShouldBe(0.0);
                }
                else
                {
                    skill.CurrentCyclePhase.ShouldBe(((skill.StepIndex % 2) + skill.StepPhase) / 2.0, 1e-12);
                    skill.SwingLeg.ShouldBe(skill.CurrentCyclePhase < 0.5 ? LegSide.Right : LegSide.Left);
                }
            }

            // 1 サイクルあたり Dt / (2 × StepPeriod) ずつ進み、5.5 ステップの間に偶数ステップの開始（2, 4）で 2 回巻き戻る
            var wraps = phases.Zip(phases.Skip(1)).Count(pair => pair.Second < pair.First);
            wraps.ShouldBe(2);
            phases.Zip(phases.Skip(1)).Where(pair => pair.Second > pair.First && pair.First > 0.0)
                .ShouldAllBe(pair => Math.Abs(pair.Second - pair.First - (Dt / (2 * p.StepPeriod))) < 1e-9);
        }

        [Fact]
        public void 歩行スキルは常に中断可能で終了しない()
        {
            var skill = new WalkSkill(RobotType.Nao());

            skill.Name.ShouldBe("Walk");
            skill.Interruptible.ShouldBeTrue();
            skill.IsFinished().ShouldBeFalse();
            skill.IsReady(World(0.0), UprightBody()).ShouldBeTrue();
        }
    }
}
