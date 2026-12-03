using System.Numerics;
using Rcss3d.Agent.Communication;
using Rcss3d.Agent.Decision;
using Rcss3d.Agent.Drawing;
using Rcss3d.Agent.Skill;

namespace Rcss3d.Agent.Tests.Drawing;

/// <summary>チェイサーの攻撃意図の RoboViz 描画（F-15・Issue #28）。</summary>
public static class BallActionVisualizerTests
{
    /// <summary>描画呼び出しを記録するスパイ。</summary>
    private sealed class SpyDrawer : IRoboVizDrawer
    {
        /// <summary>描いた線（始点・終点・色）。</summary>
        public List<(Vector3 From, Vector3 To, RgbColor Color)> Lines { get; } = [];

        /// <summary>描いた円の中心。</summary>
        public List<Vector2> Circles { get; } = [];

        /// <summary>描いた注釈の文字列。</summary>
        public List<string> Annotations { get; } = [];

        /// <inheritdoc />
        public void DrawPoint(string set, Vector3 position, float size, RgbColor color)
        {
        }

        /// <inheritdoc />
        public void DrawLine(string set, Vector3 from, Vector3 to, float thickness, RgbColor color) => Lines.Add((from, to, color));

        /// <inheritdoc />
        public void DrawCircle(string set, Vector2 center, float radius, float thickness, RgbColor color) => Circles.Add(center);

        /// <inheritdoc />
        public void DrawAnnotation(string set, Vector3 position, string text, RgbColor color) => Annotations.Add(text);

        /// <inheritdoc />
        public void DrawAgentAnnotation(TeamSide side, int unum, string? text, RgbColor color)
        {
        }

        /// <inheritdoc />
        public void SwapBuffers(string set)
        {
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    public class 攻撃意図を線とラベルで描く
    {
        [Fact]
        public void シュートはボールから狙い点への赤い線と円とラベルを描く()
        {
            var drawer = new SpyDrawer();
            var plan = new BallActionPlan(BallActionKind.Shoot, new Vector2(9f, 0f), new Vector2(15f, 0.7f), KickKind.PowerShot);

            BallActionVisualizer.Draw(drawer, "l_2_status", plan);

            var line = drawer.Lines.ShouldHaveSingleItem();
            new Vector2(line.From.X, line.From.Y).ShouldBe(plan.Ball);
            new Vector2(line.To.X, line.To.Y).ShouldBe(plan.Target);
            line.Color.ShouldBe(RgbColor.Red);
            drawer.Circles.ShouldBe([plan.Target]);
            drawer.Annotations.ShouldBe(["SHOOT PowerShot"]);
        }

        [Fact]
        public void パスは受け手への線とラベルを描き右チームでは絶対座標へ反転する()
        {
            var drawer = new SpyDrawer();
            var plan = new BallActionPlan(BallActionKind.Pass, new Vector2(1f, 2f), new Vector2(4f, 3f), KickKind.Pass, 9);

            BallActionVisualizer.Draw(drawer, "r_2_status", plan, -1f);

            var line = drawer.Lines.ShouldHaveSingleItem();
            new Vector2(line.To.X, line.To.Y).ShouldBe(new Vector2(-4f, -3f));
            line.Color.ShouldBe(RgbColor.Cyan);
            drawer.Annotations.ShouldBe(["PASS #9 Pass"]);
        }

        [Fact]
        public void ドリブルは運ぶ向きの線を一定の長さまでに縮めて描く()
        {
            var drawer = new SpyDrawer();
            var plan = new BallActionPlan(BallActionKind.Dribble, Vector2.Zero, SoccerDecisionMaker.OpponentGoal, null);

            BallActionVisualizer.Draw(drawer, "l_2_status", plan);

            var line = drawer.Lines.ShouldHaveSingleItem();
            new Vector2(line.To.X, line.To.Y).Length().ShouldBe(BallActionVisualizer.DribbleLineLength, 1e-4f);
            line.Color.ShouldBe(RgbColor.Yellow);
            drawer.Annotations.ShouldBe(["DRIBBLE"]);
        }

        [Fact]
        public void 描画器がnullでも例外を投げない()
        {
            var plan = new BallActionPlan(BallActionKind.Clear, Vector2.Zero, SoccerDecisionMaker.OpponentGoal, KickKind.Basic);

            Should.NotThrow(() => BallActionVisualizer.Draw(null, "l_2_status", plan));
            Should.NotThrow(() => BallActionVisualizer.Draw(NullRoboVizDrawer.Instance, "l_2_status", plan));
            BallActionVisualizer.ColorOf(BallActionKind.Clear).ShouldBe(RgbColor.Orange);
        }
    }
}
