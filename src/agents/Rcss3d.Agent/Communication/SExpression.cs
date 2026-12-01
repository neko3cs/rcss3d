using System.Globalization;

namespace Rcss3d.Agent.Communication;

/// <summary>S 式のノード。アトムか子ノードのリストのいずれか。</summary>
public sealed class SExpNode
{
    /// <summary>アトム用の共有空リスト。</summary>
    private static readonly IReadOnlyList<SExpNode> NoChildren = [];

    /// <summary>ノードを作成する（生成は <see cref="FromAtom"/> / <see cref="FromList"/> 経由）。</summary>
    private SExpNode(string? atom, IReadOnlyList<SExpNode> children)
    {
        Atom = atom;
        Children = children;
    }

    /// <summary>アトムの文字列。リストなら <c>null</c>。</summary>
    public string? Atom { get; }

    /// <summary>子ノード（アトムなら空）。</summary>
    public IReadOnlyList<SExpNode> Children { get; }

    /// <summary>アトムか。</summary>
    public bool IsAtom => Atom is not null;

    /// <summary><c>(HJ ...)</c> のようなリストの先頭アトム。該当しなければ <c>null</c>。</summary>
    public string? Tag => !IsAtom && Children.Count > 0 ? Children[0].Atom : null;

    /// <summary>アトムノードを作成する。</summary>
    public static SExpNode FromAtom(string atom) => new(atom, NoChildren);

    /// <summary>リストノードを作成する。</summary>
    public static SExpNode FromList(IReadOnlyList<SExpNode> children) => new(null, children);

    /// <summary>タグが <paramref name="tag"/> の最初の子リストを探す。</summary>
    public SExpNode? Find(string tag)
    {
        foreach (var child in Children)
        {
            if (child.Tag == tag)
            {
                return child;
            }
        }
        return null;
    }

    /// <summary>タグ <paramref name="tag"/> の子リストの <paramref name="index"/> 番目のアトムを返す。</summary>
    public string? FindAtom(string tag, int index = 1)
    {
        var node = Find(tag);
        return node is not null && node.Children.Count > index ? node.Children[index].Atom : null;
    }

    /// <summary>数値を解析する。サーバーが出力する <c>nan</c>/<c>inf</c> も受け付ける。</summary>
    public static bool TryParseNumber(string? text, out double value)
    {
        if (text is null)
        {
            value = double.NaN;
            return false;
        }
        if (text.Equals("nan", StringComparison.OrdinalIgnoreCase) || text.Equals("-nan", StringComparison.OrdinalIgnoreCase))
        {
            value = double.NaN;
            return true;
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>有限の数値を解析する。<c>nan</c>/<c>inf</c> は拒否する。</summary>
    public static bool TryParseFiniteNumber(string? text, out double value) =>
        TryParseNumber(text, out value) && double.IsFinite(value);
}

/// <summary>トップレベル S 式が連結されたサーバーフレームを読み取る。</summary>
public static class SExpReader
{
    /// <summary>フレーム中のトップレベルノードをすべて読み取る。余分な <c>)</c> は無視し、閉じていないリストは捨てる。</summary>
    public static IReadOnlyList<SExpNode> ReadAll(ReadOnlySpan<char> text)
    {
        var roots = new List<SExpNode>();
        var stack = new Stack<List<SExpNode>>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '(')
            {
                stack.Push([]);
                i++;
            }
            else if (c == ')')
            {
                i++;
                if (stack.Count == 0)
                {
                    continue; // 余分な ')' はフレーム全体を失敗させず無視する
                }
                var node = SExpNode.FromList(stack.Pop());
                if (stack.Count == 0)
                {
                    roots.Add(node);
                }
                else
                {
                    stack.Peek().Add(node);
                }
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else
            {
                var start = i;
                while (i < text.Length && text[i] is not ('(' or ')') && !char.IsWhiteSpace(text[i]))
                {
                    i++;
                }
                var atom = SExpNode.FromAtom(text[start..i].ToString());
                if (stack.Count == 0)
                {
                    roots.Add(atom);
                }
                else
                {
                    stack.Peek().Add(atom);
                }
            }
        }
        // 途中で切れたフレーム: 閉じていないリストは捨てる。
        return roots;
    }
}
