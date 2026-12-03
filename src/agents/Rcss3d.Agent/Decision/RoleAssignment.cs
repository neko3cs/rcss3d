using System.Numerics;
using Rcss3d.Agent.Model;

namespace Rcss3d.Agent.Decision;

/// <summary>ロール割り当ての入力となる味方 1 人（自分を含む）の状態。</summary>
/// <param name="Unum">背番号（1〜11）。</param>
/// <param name="Position">位置（m、自チーム基準）。</param>
/// <param name="IsFallen">転倒中か。</param>
public readonly record struct TeamPlayer(int Unum, Vector2 Position, bool IsFallen);

/// <summary>1 人に割り当てた役割。</summary>
/// <param name="Unum">背番号。</param>
/// <param name="Role">役割。</param>
/// <param name="Target">向かう目標位置（m、自チーム基準）。チェイサーはボール位置。</param>
/// <param name="SlotIndex">割り当てたフォーメーション枠の番号。チェイサーは <c>null</c>。</param>
public readonly record struct AssignedRole(int Unum, TeamRole Role, Vector2 Target, int? SlotIndex);

/// <summary>ロール割り当ての結果。</summary>
/// <param name="Roles">背番号 → 割り当てた役割。</param>
/// <param name="ChaserUnum">チェイサーの背番号。ボールが不明なら <c>null</c>。</param>
/// <param name="Slots">割り当てに使ったフォーメーションの全枠。</param>
/// <param name="SupporterUnum">
/// チェイサー以外でボールの近くに居てよいサポーター（密集回避 <c>MaxTouchGroupSize = 2</c> の 2 人目）の背番号。
/// チェイサーと GK 枠を除き、ボールまでの距離 + 転倒ペナルティが最小の選手（同コストなら背番号の小さい方）。いなければ <c>null</c>。
/// </param>
public sealed record RoleAssignmentResult(IReadOnlyDictionary<int, AssignedRole> Roles, int? ChaserUnum, IReadOnlyList<FormationSlot> Slots, int? SupporterUnum = null)
{
    /// <summary>背番号 <paramref name="unum"/> の役割。割り当てていなければ <c>null</c>。</summary>
    public AssignedRole? For(int unum) => Roles.TryGetValue(unum, out var role) ? role : null;
}

/// <summary>
/// 動的ロール割り当て（F-13）。各エージェントが同じ入力から同じ結果を得られるよう、決定的な規則だけで割り当てる。
/// <list type="number">
/// <item>チェイサー: ボールに最も近い選手（転倒中は <see cref="FallenPenalty"/> を加算、同距離なら背番号の小さい方）。
/// GK（背番号 1）は、ボールが自陣ペナルティエリア内にあるときか、他に選手がいないときだけ候補にする。</item>
/// <item>GK: 背番号 1 がチェイサーでなければ GK 枠に固定する。</item>
/// <item>残りの選手: GK 以外の枠を <see cref="Formation.FieldSlotPriority"/> の順に人数分だけ選び、移動距離の総和が最小になるよう
/// ハンガリー法（Kuhn-Munkres）で割り当てる。</item>
/// </list>
/// 1 人（1 対 1）なら自分がチェイサー、部分的なチーム（3 対 3 など）や 11 人でも動作する。
/// </summary>
public static class RoleAssignment
{
    /// <summary>GK の背番号。</summary>
    public const int GoalkeeperUnum = 1;

    /// <summary>チェイサー選択で転倒中の選手に加える距離のペナルティ（m）。起き上がりに数秒かかるため。</summary>
    public const double FallenPenalty = 3.0;

    /// <summary>自陣ペナルティエリアの前端 x（m、ゴールライン −15 から 1.8 m）。</summary>
    public const double PenaltyAreaMaxX = (-FieldLandmarks.FieldLength / 2.0) + 1.8;

    /// <summary>自陣ペナルティエリアの y の半幅（m、幅 3.9 m の半分）。</summary>
    public const double PenaltyAreaHalfWidth = 3.9 / 2.0;

    /// <summary>
    /// 役割を割り当てる。背番号が 1〜11 でない・位置が非有限の選手は無視し、同じ背番号は最初の 1 人だけを使う。
    /// </summary>
    /// <param name="players">自分を含む味方。</param>
    /// <param name="ball">ボール位置（m）。不明なら <c>null</c>（チェイサーなし、フォーメーションはボールが原点にあるとみなす）。</param>
    /// <param name="tactics">戦術係数。<c>null</c> なら <see cref="TacticsParameters.Default"/>。</param>
    /// <param name="excludeFromChase">
    /// チェイサーの候補から外す背番号（キックオフ直後の二度蹴り防止など）。<c>null</c> なら除外しない。
    /// 除外した結果候補がいなければチェイサーなしになる。
    /// </param>
    /// <param name="goalkeeperMayChase">
    /// ボールの位置に関わらず GK をチェイサー候補に含めるか（自チームのゴールキックで GK に蹴らせるため）。既定 <c>false</c>。
    /// </param>
    public static RoleAssignmentResult Assign(
        IReadOnlyList<TeamPlayer> players,
        Vector2? ball,
        TacticsParameters? tactics = null,
        int? excludeFromChase = null,
        bool goalkeeperMayChase = false)
    {
        var valid = players
            .Where(p => p.Unum is >= 1 and <= Formation.SlotCount && float.IsFinite(p.Position.X) && float.IsFinite(p.Position.Y))
            .DistinctBy(p => p.Unum)
            .OrderBy(p => p.Unum)
            .ToList();
        var slots = Formation.ComputeSlots(ball ?? Vector2.Zero, tactics);
        var roles = new Dictionary<int, AssignedRole>();
        var fallenPenalty = (tactics ?? TacticsParameters.Default).FallenPenalty;

        int? chaser = null;
        var candidates = excludeFromChase is { } excluded ? valid.Where(p => p.Unum != excluded).ToList() : valid;
        if (ball is { } b && SelectChaser(candidates, b, fallenPenalty, valid, goalkeeperMayChase) is { } c)
        {
            chaser = c.Unum;
            roles[c.Unum] = new AssignedRole(c.Unum, TeamRole.Chaser, b, null);
        }

        if (valid.Any(p => p.Unum == GoalkeeperUnum) && chaser != GoalkeeperUnum)
        {
            roles[GoalkeeperUnum] = new AssignedRole(GoalkeeperUnum, TeamRole.Goalkeeper, slots[0].Position, 0);
        }

        var remaining = valid.Where(p => !roles.ContainsKey(p.Unum)).ToList();
        var fieldSlots = Formation.FieldSlotPriority.Take(remaining.Count).Select(i => slots[i]).ToList();
        if (remaining.Count > 0)
        {
            var cost = new double[remaining.Count, fieldSlots.Count];
            for (var i = 0; i < remaining.Count; i++)
            {
                for (var j = 0; j < fieldSlots.Count; j++)
                {
                    cost[i, j] = Vector2.Distance(remaining[i].Position, fieldSlots[j].Position);
                }
            }
            var assignment = SolveAssignment(cost);
            for (var i = 0; i < remaining.Count; i++)
            {
                var slot = fieldSlots[assignment[i]];
                roles[remaining[i].Unum] = new AssignedRole(remaining[i].Unum, slot.Role, slot.Position, slot.Index);
            }
        }
        int? supporter = null;
        if (ball is { } ballPosition)
        {
            supporter = valid
                .Where(p => p.Unum != chaser && roles[p.Unum].Role != TeamRole.Goalkeeper)
                .OrderBy(p => Vector2.Distance(p.Position, ballPosition) + (p.IsFallen ? fallenPenalty : 0.0))
                .ThenBy(p => p.Unum)
                .Select(p => (int?)p.Unum)
                .FirstOrDefault();
        }
        return new RoleAssignmentResult(roles, chaser, slots, supporter);
    }

    /// <summary>ボールが自陣ペナルティエリア内にあるか。</summary>
    public static bool IsInOwnPenaltyArea(Vector2 position) =>
        position.X <= PenaltyAreaMaxX && Math.Abs(position.Y) <= PenaltyAreaHalfWidth;

    /// <summary>
    /// チェイサーを選ぶ。候補はフィールドプレーヤー全員と、ボールが自陣ペナルティエリア内にあるか他に選手がいなければ GK。
    /// コストはボールまでの距離 + 転倒ペナルティで、同コストなら背番号の小さい方（入力は背番号順）。候補がいなければ <c>null</c>。
    /// 「他に選手がいない」の判定はチェイサー候補から除外した選手も含む <paramref name="team"/> で行う。
    /// <paramref name="goalkeeperMayChase"/> なら GK を常に候補にする。
    /// </summary>
    private static TeamPlayer? SelectChaser(
        IReadOnlyList<TeamPlayer> players,
        Vector2 ball,
        double fallenPenalty,
        IReadOnlyList<TeamPlayer> team,
        bool goalkeeperMayChase)
    {
        var goalkeeperEligible = goalkeeperMayChase || IsInOwnPenaltyArea(ball) || team.All(p => p.Unum == GoalkeeperUnum);
        TeamPlayer? best = null;
        var bestCost = double.PositiveInfinity;
        foreach (var p in players)
        {
            if (p.Unum == GoalkeeperUnum && !goalkeeperEligible)
            {
                continue;
            }
            var cost = Vector2.Distance(p.Position, ball) + (p.IsFallen ? fallenPenalty : 0.0);
            if (cost < bestCost)
            {
                best = p;
                bestCost = cost;
            }
        }
        return best;
    }

    /// <summary>
    /// ハンガリー法（Kuhn-Munkres、ポテンシャル法 O(n²m)）で、行（選手）を列（枠）へ重複なく割り当てて総コストを最小化する。
    /// 行数は列数以下であること。戻り値は行ごとの割り当て列番号。
    /// </summary>
    /// <exception cref="ArgumentException">行数が列数を超える、またはコストに非有限値を含む。</exception>
    internal static int[] SolveAssignment(double[,] cost)
    {
        var n = cost.GetLength(0);
        var m = cost.GetLength(1);
        if (n > m)
        {
            throw new ArgumentException("The number of rows must not exceed the number of columns.", nameof(cost));
        }
        foreach (var c in cost)
        {
            if (!double.IsFinite(c))
            {
                throw new ArgumentException("Costs must be finite.", nameof(cost));
            }
        }

        // 1 始まりの添字で、u・v は行・列のポテンシャル、p[j] は列 j に割り当てた行、way は増加路の復元用。
        var u = new double[n + 1];
        var v = new double[m + 1];
        var p = new int[m + 1];
        var way = new int[m + 1];
        for (var i = 1; i <= n; i++)
        {
            p[0] = i;
            var j0 = 0;
            var minv = new double[m + 1];
            var used = new bool[m + 1];
            Array.Fill(minv, double.PositiveInfinity);
            do
            {
                used[j0] = true;
                var i0 = p[j0];
                var delta = double.PositiveInfinity;
                var j1 = 0;
                for (var j = 1; j <= m; j++)
                {
                    if (used[j])
                    {
                        continue;
                    }
                    var cur = cost[i0 - 1, j - 1] - u[i0] - v[j];
                    if (cur < minv[j])
                    {
                        minv[j] = cur;
                        way[j] = j0;
                    }
                    if (minv[j] < delta)
                    {
                        delta = minv[j];
                        j1 = j;
                    }
                }
                for (var j = 0; j <= m; j++)
                {
                    if (used[j])
                    {
                        u[p[j]] += delta;
                        v[j] -= delta;
                    }
                    else
                    {
                        minv[j] -= delta;
                    }
                }
                j0 = j1;
            }
            while (p[j0] != 0);
            do
            {
                var j1 = way[j0];
                p[j0] = p[j1];
                j0 = j1;
            }
            while (j0 != 0);
        }

        var result = new int[n];
        for (var j = 1; j <= m; j++)
        {
            if (p[j] != 0)
            {
                result[p[j] - 1] = j - 1;
            }
        }
        return result;
    }
}
