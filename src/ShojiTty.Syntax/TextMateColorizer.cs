using ShojiTty.Controls;
using TextMateSharp.Grammars;

namespace ShojiTty.Syntax;

/// <summary>
/// Colours a line with a TextMate grammar: its tokens' scopes become
/// <see cref="SyntaxRole"/>s (the innermost scope that means something
/// wins, as in VS Code), and the grammar's rule stack is the state the next
/// line starts from (a block comment or a here-string still open).
/// </summary>
internal sealed class TextMateColorizer(IGrammar grammar, string language) : ILineColorizer
{
    // A line that takes longer is left as far as it got: a pathological line
    // never stalls the view (TextMate stops at the limit and returns its tokens so far).
    private static readonly TimeSpan TimeLimit = TimeSpan.FromMilliseconds(50);

    // Scope prefixes to roles, the more particular first: a scope is matched
    // against each, and the first that fits wins. As VS Code's Dark+ reads them.
    private static readonly (string Prefix, SyntaxRole Role)[] Scopes =
    [
        ("comment", SyntaxRole.Comment),
        ("punctuation.definition.comment", SyntaxRole.Comment),
        ("string", SyntaxRole.StringLiteral),
        ("punctuation.definition.string", SyntaxRole.StringLiteral),
        ("constant.numeric", SyntaxRole.NumberLiteral),
        ("constant.language", SyntaxRole.Constant),
        ("constant.character", SyntaxRole.StringLiteral),
        ("constant.other", SyntaxRole.Constant),
        ("support.constant", SyntaxRole.Constant),
        ("variable.language", SyntaxRole.Keyword),
        ("variable", SyntaxRole.VariableName),
        ("support.variable", SyntaxRole.VariableName),
        ("entity.name.tag", SyntaxRole.TagName),
        ("entity.other.attribute-name", SyntaxRole.AttributeName),
        ("entity.name.function", SyntaxRole.FunctionName),
        ("support.function", SyntaxRole.FunctionName),
        ("meta.function-call.generic", SyntaxRole.FunctionName),
        ("entity.name.type", SyntaxRole.TypeName),
        ("entity.name.class", SyntaxRole.TypeName),
        ("entity.other.inherited-class", SyntaxRole.TypeName),
        ("support.type", SyntaxRole.TypeName),
        ("support.class", SyntaxRole.TypeName),
        ("storage.type", SyntaxRole.Keyword),
        ("storage.modifier", SyntaxRole.Keyword),
        ("keyword.operator", SyntaxRole.None),
        ("keyword", SyntaxRole.Keyword),
        ("markup.heading", SyntaxRole.Heading),
        ("entity.name.section", SyntaxRole.Heading),
    ];

    /// <inheritdoc/>
    public string Language { get; } = language;

    /// <inheritdoc/>
    public ColorizedLine Colorize(string line, object? state)
    {
        ArgumentNullException.ThrowIfNull(line);
        var result = grammar.TokenizeLine(line, state as IStateStack, TimeLimit);
        var spans = new List<SyntaxSpan>();
        foreach (var token in result.Tokens)
        {
            var start = Math.Min(token.StartIndex, line.Length);
            var end = Math.Min(token.EndIndex, line.Length);
            var role = RoleOf(token.Scopes);
            if (end <= start || role == SyntaxRole.None)
            {
                continue;
            }

            // Runs of one role are one span: the view draws fewer pieces.
            if (spans.Count > 0 && spans[^1] is var last && last.Role == role && last.Start + last.Length == start)
            {
                spans[^1] = last with { Length = end - last.Start };
            }
            else
            {
                spans.Add(new SyntaxSpan(start, end - start, role));
            }
        }

        return new ColorizedLine(spans, result.RuleStack);
    }

    /// <summary>The role of a token: its innermost scope that maps to one.</summary>
    internal static SyntaxRole RoleOf(IReadOnlyList<string> scopes)
    {
        for (var i = scopes.Count - 1; i >= 0; i--)
        {
            foreach (var (prefix, role) in Scopes)
            {
                if (Matches(scopes[i], prefix))
                {
                    return role;
                }
            }
        }

        return SyntaxRole.None;
    }

    // "string" matches "string" and "string.quoted.double.cs", not "stringify".
    private static bool Matches(string scope, string prefix) =>
        scope.StartsWith(prefix, StringComparison.Ordinal) && (scope.Length == prefix.Length || scope[prefix.Length] == '.');
}
