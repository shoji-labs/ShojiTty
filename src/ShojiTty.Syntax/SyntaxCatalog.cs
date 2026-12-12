using ShojiTty.Controls;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace ShojiTty.Syntax;

/// <summary>
/// A language for some files, beyond what the bundled grammars claim:
/// MSBuild's projects are XML, Gradle's scripts Groovy; or a grammar of
/// one's own (a <c>.tmLanguage.json</c> file).
/// </summary>
/// <param name="Name">What it is called (<c>MSBuild</c>).</param>
/// <param name="Grammar">The bundled language it uses (<c>xml</c>), or a grammar file's path.</param>
/// <param name="Extensions">Endings that take it, with their dot (<c>.csproj</c>, <c>.gradle.kts</c>).</param>
/// <param name="FileNames">Whole names that take it (<c>Directory.Build.props</c>, <c>Jenkinsfile</c>).</param>
public sealed record SyntaxAssociation(string Name, string Grammar, IReadOnlyList<string> Extensions, IReadOnlyList<string>? FileNames = null);

/// <summary>
/// The languages ShojiTty colours: the TextMate grammars bundled with
/// TextMateSharp (VS Code's: C#, PowerShell, XML, JSON, YAML, Markdown,
/// Python, Go, Rust, C++, SQL, shell scripts... about fifty), plus the
/// associations a host adds. A grammar is read the first time a file of its
/// language is shown; a colorizer is cheap and holds no file.
/// </summary>
public sealed class SyntaxCatalog
{
    private readonly RegistryOptions _options = new(ThemeName.DarkPlus); // the theme is unused: roles come from ShojiTty's Theme
    private readonly Registry _registry;
    private readonly List<SyntaxAssociation> _associations;
    private readonly Dictionary<string, IGrammar?> _grammars = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new(); // net8.0 has no Lock

    // A line that enters the rules most languages share (names, strings,
    // numbers, comments, tags), so their expressions are compiled and
    // the native library is loaded when the grammar is read, off the UI thread.
    private const string WarmUp = "class Name { x = \"text\" + 'c' * 42; } // comment # comment <tag name=\"value\">";

    /// <summary>The bundled grammars, and <paramref name="associations"/> before them.</summary>
    public SyntaxCatalog(IEnumerable<SyntaxAssociation>? associations = null)
    {
        RegexEngineLocation.Register();
        _registry = new Registry(_options);
        _associations = associations?.ToList() ?? [];
    }

    /// <summary>The bundled languages' ids (<c>csharp</c>, <c>powershell</c>, <c>xml</c>...).</summary>
    public IReadOnlyList<string> Languages => _options.GetAvailableLanguages().Select(l => l.Id).Order(StringComparer.Ordinal).ToList();

    /// <summary>
    /// A colorizer for <paramref name="fileName"/>: an association's by whole
    /// name, then by the longest ending; else the bundled grammar for its
    /// extension. Null when no grammar takes it.
    /// </summary>
    public ILineColorizer? ForFile(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var name = Path.GetFileName(fileName);
        var association =
            _associations.FirstOrDefault(a => a.FileNames?.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) == true)
            ?? _associations
                .SelectMany(a => a.Extensions.Select(e => (Association: a, Extension: e)))
                .Where(pair => name.EndsWith(pair.Extension, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(pair => pair.Extension.Length)
                .Select(pair => pair.Association)
                .FirstOrDefault();
        if (association is not null)
        {
            return Colorizer(association.Grammar, association.Name);
        }

        var extension = Path.GetExtension(name);
        return extension.Length == 0 || _options.GetLanguageByExtension(extension) is not { } language
            ? null
            : Colorizer(language.Id, NameOf(language));
    }

    /// <summary>A colorizer for a bundled language by its id (<c>powershell</c>), or a grammar file; null when there is none.</summary>
    public ILineColorizer? ForLanguage(string grammar)
    {
        ArgumentNullException.ThrowIfNull(grammar);
        var language = _options.GetAvailableLanguages().FirstOrDefault(l => l.Id.Equals(grammar, StringComparison.OrdinalIgnoreCase));
        return Colorizer(grammar, language is null ? Path.GetFileNameWithoutExtension(grammar) : NameOf(language));
    }

    /// <summary>
    /// A colorizer for a language as a code block names it (a Markdown
    /// fence's <c>powershell</c>, <c>C#</c>, <c>ps1</c>, <c>sh</c>): an
    /// association's name, a bundled language's id or alias, else the
    /// extension a file of it would have. Null when none takes it.
    /// </summary>
    public ILineColorizer? ForName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var wanted = name.Trim();
        if (wanted.Length == 0 || wanted.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        if (_associations.FirstOrDefault(a => a.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) is { } association)
        {
            return Colorizer(association.Grammar, association.Name);
        }

        var language = _options.GetAvailableLanguages().FirstOrDefault(l =>
            l.Id.Equals(wanted, StringComparison.OrdinalIgnoreCase) || l.Aliases?.Any(a => a.Equals(wanted, StringComparison.OrdinalIgnoreCase)) == true);
        return language is not null ? Colorizer(language.Id, NameOf(language)) : ForFile("code." + wanted);
    }

    private TextMateColorizer? Colorizer(string grammar, string name) =>
        Grammar(grammar) is { } loaded ? new TextMateColorizer(loaded, name) : null;

    // A bundled language's grammar by its id, or a grammar file by its path; read once, kept.
    private IGrammar? Grammar(string grammar)
    {
        lock (_gate)
        {
            if (!_grammars.TryGetValue(grammar, out var loaded))
            {
                loaded = File.Exists(grammar)
                    ? _registry.LoadGrammarFromPathSync(grammar, 0, null)
                    : _options.GetScopeByLanguageId(grammar) is { Length: > 0 } scope ? _registry.LoadGrammar(scope) : null;
                loaded?.TokenizeLine(WarmUp); // with no time limit: a cold grammar's first line ran past the colorizer's, and came back plain
                _grammars[grammar] = loaded;
            }

            return loaded;
        }
    }

    // As people write it: the language's first alias (C#, PowerShell), else its id.
    private static string NameOf(Language language) =>
        language.Aliases is { Count: > 0 } aliases ? aliases[0] : language.Id;
}
