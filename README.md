# ShojiTty

Libraries for console applications on .NET 8 and later, on Windows, Linux and
macOS. None of them depends on PowerShell. PwrZTree is built on them.

## What you can build

PwrZTree, a file manager for the terminal, is built entirely on these
libraries: overlapping windows, menus, the mouse, themes, and a live console
inside a window.

![A data viewer beside a live PowerShell console, each in its own window](https://raw.githubusercontent.com/shoji-labs/infrastructure/main/assets/shojitty/windows-and-console.png)

![A Markdown document rendered in the terminal: headings, lists, a table, highlighted code](https://raw.githubusercontent.com/shoji-labs/infrastructure/main/assets/shojitty/markdown-viewer.png)

| Package | What it is |
| --- | --- |
| `ShojiTty.Terminal` | Transactional VT output: record a frame, commit it with one write. Escape sequences stay out of application code. Also a screen model that keeps a program's output as cells with history, as a terminal multiplexer does. |
| `ShojiTty.Pty` | A portable pseudo console: run a program on ConPTY or a Unix pseudo terminal, read and write its VT streams. Pure C#. |
| `ShojiTty.Controls` | The UI framework: element tree, layout, input dispatch, focus, commands, themes, windows, controls. |
| `ShojiTty.Hosting` | The application host: terminal, UI thread, input thread, frames, resize. |
| `ShojiTty.Markdown` | Markdown documents laid out for a console view. |
| `ShojiTty.Syntax` | Source code colours from TextMate grammars. |
| `ShojiTty` | All six of the above: no code of its own, only the dependencies. |

`ShojiTty.Hosting` brings Terminal, Controls and Pty with it; start there for
a full-screen application.

## Layering

Controls depends on Terminal only and never writes to the terminal: it draws
into a surface, and the host puts frames on the wire. Terminal knows nothing
of the UI. Tests enforce both.

Terminal, Pty, Controls and Hosting compile ahead of time (`PublishAot`)
without trimming warnings; keep them that way.

## Build

```powershell
dotnet build   # warnings are errors
dotnet test
dotnet pack    # the seven packages
```

## Releases

Pull request titles follow Conventional Commits; release-please turns them
into a release, and each release pushes the packages, all at the repository's
version, to [nuget.org](https://www.nuget.org/packages?q=ShojiTty), where
they are public, and to the organisation's GitHub Packages feed.
