# ShojiTty

The console UI framework that PwrZTree was built on, extracted into its own
repository.

ShojiTty's controls: elements (the View in MVC), input dispatch (hit testing,
logical focus), commands, themes, windows and generic controls. No PowerShell
dependency: reusable, and testable by drawing into a Surface.

The split into projects (mirroring their layout in the PwrZTree repository):

| Project | Role |
| --- | --- |
| `ShojiTty.Terminal` | Console surfaces: cells, colours, drawing, input events. |
| `ShojiTty.Controls` | Elements, input dispatch, commands, themes, windows, generic controls. |
| `ShojiTty.Pty` | PTY hosting. |
| `ShojiTty.Markdown` | Markdown rendering to a Surface. |
| `ShojiTty.Syntax` | Syntax highlighting. |
| `ShojiTty.Hosting` | Host integration (PowerShell surface plumbing). |

Products like PwrZTree keep their own controls (`PwrZTree.Controls`,
`PwrZTree.Widgets`) on top of this framework.
