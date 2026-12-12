using ShojiTty.Controls;

namespace ShojiTty.Syntax.Tests;

/// <summary>TextMate grammars behind ILineColorizer: what each language's lines become, and which file takes which.</summary>
public class SyntaxCatalogTests
{
    private static readonly SyntaxAssociation MsBuild = new("MSBuild", "xml", [".csproj", ".props", ".targets", ".proj"]);
    private static readonly SyntaxAssociation Gradle = new("Gradle", "groovy", [".gradle"]);
    private static readonly SyntaxCatalog Catalog = new([MsBuild, Gradle]);

    // The text of each span in the line, with its role.
    private static List<(string Text, SyntaxRole Role)> Runs(string line, ColorizedLine colors) =>
        colors.Spans.Select(s => (line.Substring(s.Start, s.Length), s.Role)).ToList();

    private static ILineColorizer For(string fileName) =>
        Catalog.ForFile(fileName) ?? throw new InvalidOperationException($"no grammar takes {fileName}");

    [Fact]
    public void A_csharp_line_has_its_keywords_type_and_comment()
    {
        const string line = "public class Viewer // the view";
        const string type = "Viewer", comment = "// the view";

        var runs = Runs(line, For("Program.cs").Colorize(line, null));

        Assert.Contains(("public", SyntaxRole.Keyword), runs);
        Assert.Contains(("class", SyntaxRole.Keyword), runs);
        Assert.Contains((type, SyntaxRole.TypeName), runs);
        Assert.Contains((comment, SyntaxRole.Comment), runs);
    }

    [Fact]
    public void A_block_comment_goes_on_to_the_next_line_through_the_state()
    {
        const string first = "/* a comment that", second = "goes on */ int count = 42;";
        const string number = "42", rest = "goes on */";
        var colorizer = For("Program.cs");

        var opened = colorizer.Colorize(first, null);
        var closed = Runs(second, colorizer.Colorize(second, opened.EndState));
        var fresh = Runs(second, colorizer.Colorize(second, null));

        Assert.Equal((rest, SyntaxRole.Comment), closed[0]);
        Assert.Contains((number, SyntaxRole.NumberLiteral), closed);
        Assert.DoesNotContain((rest, SyntaxRole.Comment), fresh); // without the state, the line is not known to be in a comment
    }

    [Fact]
    public void A_powershell_line_has_its_variable_string_and_comment()
    {
        const string line = "$name = \"hello\" # greet";
        const string variable = "name", text = "hello", comment = "# greet";

        var runs = Runs(line, For("Profile.ps1").Colorize(line, null));

        Assert.Contains(runs, r => r.Role == SyntaxRole.VariableName && r.Text.Contains(variable, StringComparison.Ordinal));
        Assert.Contains(runs, r => r.Role == SyntaxRole.StringLiteral && r.Text.Contains(text, StringComparison.Ordinal));
        Assert.Contains((comment, SyntaxRole.Comment), runs);
    }

    [Fact]
    public void An_msbuild_project_is_xml_with_its_tags_and_attributes()
    {
        const string line = "<Project Sdk=\"Microsoft.NET.Sdk\">";
        const string tag = "Project", attribute = "Sdk", value = "Microsoft.NET.Sdk";
        var colorizer = For("PwrZTree.csproj");

        var runs = Runs(line, colorizer.Colorize(line, null));

        Assert.Equal(MsBuild.Name, colorizer.Language);
        Assert.Contains((tag, SyntaxRole.TagName), runs);
        Assert.Contains((attribute, SyntaxRole.AttributeName), runs);
        Assert.Contains(runs, r => r.Role == SyntaxRole.StringLiteral && r.Text.Contains(value, StringComparison.Ordinal));
    }

    [Fact]
    public void A_gradle_script_is_groovy()
    {
        const string line = "implementation 'org.slf4j:slf4j-api:2.0.9' // logging";
        const string coordinates = "org.slf4j:slf4j-api:2.0.9", comment = "// logging";
        var colorizer = For("build.gradle");

        var runs = Runs(line, colorizer.Colorize(line, null));

        Assert.Equal(Gradle.Name, colorizer.Language);
        Assert.Contains(runs, r => r.Role == SyntaxRole.StringLiteral && r.Text.Contains(coordinates, StringComparison.Ordinal));
        Assert.Contains((comment, SyntaxRole.Comment), runs);
    }

    [Fact]
    public void The_longest_ending_and_a_whole_name_win()
    {
        const string script = "Kotlin script", gradleScript = "Gradle Kotlin", jenkins = "Jenkins";
        var catalog = new SyntaxCatalog(
        [
            new SyntaxAssociation(script, "groovy", [".kts"]),
            new SyntaxAssociation(gradleScript, "groovy", [".gradle.kts"]),
            new SyntaxAssociation(jenkins, "groovy", [], ["Jenkinsfile"]),
        ]);

        Assert.Equal(gradleScript, catalog.ForFile("build.gradle.kts")?.Language);
        Assert.Equal(script, catalog.ForFile("tool.kts")?.Language);
        Assert.Equal(jenkins, catalog.ForFile(Path.Combine("ci", "Jenkinsfile"))?.Language);
    }

    [Fact]
    public void A_bundled_language_takes_its_own_extensions_and_others_take_none()
    {
        Assert.NotNull(Catalog.ForFile("script.py"));
        Assert.NotNull(Catalog.ForFile("notes.md"));
        Assert.Null(Catalog.ForFile("picture.unknownext"));
        Assert.Null(Catalog.ForFile("README"));
    }

    [Fact]
    public void An_operator_is_plain_and_the_innermost_scope_decides()
    {
        string[] operatorScopes = ["source.cs", "keyword.operator.assignment.cs"];
        string[] stringInComment = ["source.cs", "comment.block.cs", "string.quoted.double.cs"];
        string[] notAString = ["source.cs", "stringify.cs"];

        Assert.Equal(SyntaxRole.None, TextMateColorizer.RoleOf(operatorScopes));
        Assert.Equal(SyntaxRole.StringLiteral, TextMateColorizer.RoleOf(stringInComment));
        Assert.Equal(SyntaxRole.None, TextMateColorizer.RoleOf(notAString));
    }
}
