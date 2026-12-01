using System.Globalization;

namespace Rcss3d.Agent.Communication;

/// <summary>A node of an S-expression: either an atom or a list of child nodes.</summary>
public sealed class SExpNode
{
    private static readonly IReadOnlyList<SExpNode> NoChildren = [];

    private SExpNode(string? atom, IReadOnlyList<SExpNode> children)
    {
        Atom = atom;
        Children = children;
    }

    /// <summary>Atom text, or <c>null</c> when this node is a list.</summary>
    public string? Atom { get; }

    public IReadOnlyList<SExpNode> Children { get; }

    public bool IsAtom => Atom is not null;

    /// <summary>The leading atom of a list such as <c>(HJ ...)</c>, or <c>null</c>.</summary>
    public string? Tag => !IsAtom && Children.Count > 0 ? Children[0].Atom : null;

    public static SExpNode FromAtom(string atom) => new(atom, NoChildren);

    public static SExpNode FromList(IReadOnlyList<SExpNode> children) => new(null, children);

    /// <summary>Finds the first child list whose tag equals <paramref name="tag"/>.</summary>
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

    /// <summary>Returns the atom at <paramref name="index"/> of the child list tagged <paramref name="tag"/>.</summary>
    public string? FindAtom(string tag, int index = 1)
    {
        var node = Find(tag);
        return node is not null && node.Children.Count > index ? node.Children[index].Atom : null;
    }

    /// <summary>Parses a number, accepting <c>nan</c>/<c>inf</c> as produced by the server.</summary>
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

    /// <summary>Parses a finite number, rejecting <c>nan</c> and <c>inf</c>.</summary>
    public static bool TryParseFiniteNumber(string? text, out double value) =>
        TryParseNumber(text, out value) && double.IsFinite(value);
}

/// <summary>Reads a server frame, which is a concatenation of top-level S-expressions.</summary>
public static class SExpReader
{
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
                    continue; // stray ')' — ignore rather than fail the whole frame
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
        // Truncated frame: unclosed lists are dropped.
        return roots;
    }
}
