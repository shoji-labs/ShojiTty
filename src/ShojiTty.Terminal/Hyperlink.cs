using System.Text;

namespace ShojiTty.Terminal;

/// <summary>
/// A terminal hyperlink (OSC 8): a target URI and an optional id. Cells with
/// the same URI and id are highlighted together on hover, even across lines
/// or partial redraws, so give every link that is drawn in pieces a stable id.
/// </summary>
/// <remarks>
/// Terminals that do not support OSC 8 ignore it and show plain text. There is
/// no way to detect support.
/// </remarks>
public sealed record Hyperlink
{
    /// <summary>De facto maximum URI length (VTE and iTerm2 limit it to 2083 bytes).</summary>
    public const int MaxUriLength = 2000;

    /// <summary>Creates a link. The URI must be absolute; non-ASCII is percent-encoded.</summary>
    /// <param name="uri">The target.</param>
    /// <param name="id">Groups the cells of one link; printable ASCII without ':' or ';'.</param>
    public Hyperlink(Uri uri, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            throw new ArgumentException($"A hyperlink needs an absolute URI: '{uri}'.", nameof(uri));
        }

        // AbsoluteUri is percent-encoded ASCII; check the result anyway.
        var text = uri.AbsoluteUri;
        if (text.Length > MaxUriLength)
        {
            throw new ArgumentException($"The URI is {text.Length} characters; terminals accept about {MaxUriLength}.", nameof(uri));
        }

        if (!IsPrintableAscii(text))
        {
            throw new ArgumentException("The URI must be printable ASCII (32-126) after encoding.", nameof(uri));
        }

        if (id is not null && (id.Length == 0 || !IsPrintableAscii(id) || id.Contains(':', StringComparison.Ordinal) || id.Contains(';', StringComparison.Ordinal)))
        {
            throw new ArgumentException("A hyperlink id must be printable ASCII without ':' or ';'.", nameof(id));
        }

        Uri = text;
        Id = id;
    }

    /// <summary>The encoded target URI.</summary>
    public string Uri { get; }

    /// <summary>The grouping id, if any.</summary>
    public string? Id { get; }

    /// <summary>
    /// A <c>file://</c> link to a local path: <c>file:///</c> and the full
    /// path (<c>file:///C:/Users/a%20b.txt</c>, <c>file:///home/a.txt</c>), no
    /// host (user, 2026-10-24). With this machine's name as the host, Windows
    /// read the link as a network path (<c>\\HOST\C:\…</c>) and could not
    /// open it.
    /// </summary>
    public static Hyperlink ForFile(string path, string? id = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = Path.GetFullPath(path).Replace('\\', '/');
        var builder = new UriBuilder(System.Uri.UriSchemeFile, string.Empty)
        {
            Path = full.StartsWith('/') ? full : "/" + full,
        };
        return new Hyperlink(builder.Uri, id);
    }

    private static bool IsPrintableAscii(string s)
    {
        foreach (var c in s)
        {
            if (c < 32 || c > 126)
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override string ToString() => Id is null ? Uri : $"{Uri} (id={Id})";
}
