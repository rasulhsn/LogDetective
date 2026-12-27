# Contributing

Bug reports, ideas and pull requests are welcome.

## Report a bug

Open an [issue](https://github.com/rasulhsn/LogDetective/issues/new/choose) and give the steps, what you expected and what happened. A few
lines of the log help a lot. **Remove names, tokens and other private data first.** Security problems belong in a private report: see
[SECURITY.md](SECURITY.md).

## Set up

You need Windows and the .NET 10 SDK.

```powershell
git clone https://github.com/rasulhsn/LogDetective.git
cd LogDetective
dotnet build
dotnet test LogDetective.sln
```

`LogDetective.sln` opens in Visual Studio, Rider and VS Code. The tests of the user interface open windows outside the visible
screen.

## Where things are

| Project | Contains | May use |
|---|---|---|
| `LogDetective.Domain` | Records, queries, definitions | nothing |
| `LogDetective.Application` | LDQL, relationships, patterns, checks, reports, contracts | Domain |
| `LogDetective.Infrastructure` | Connectors, parsers, index, storage | Application |
| `LogDetective.Desktop` | WPF pages and view models | all |

The design and the reasons are in [architecture.md](docs/platform/architecture.md). `ArchitectureTests` checks the borders between the parts.

## Rules

- The build has no warnings, and all tests pass.
- Every fixed bug gets a test that fails without the fix.
- Pages contain no logic; view models contain no engine logic. Long work runs outside the UI thread.
- Colours, sizes and styles come from `Themes`. Check both themes.
- Sources are only read.
- Never hide incomplete results, and never present a guess as a fact.
- Think twice before adding a package. The application has few, on purpose.
- Follow the style of the code around you. Comments explain *why*.

## Special tests

| What | How |
|---|---|
| Connectors against real servers | [tests/environments](tests/environments/README.md) |
| Speed and reaction of the window | [benchmarks.md](docs/platform/benchmarks.md) |
| Documentation: queries, links and examples | Part of `dotnet test` (`DocumentationTests`) |
| New pictures for the documentation | See below |

```powershell
$env:LOGDETECTIVE_PICTURES = "$PWD\docs\assets\screenshots"
dotnet test tests/LogDetective.Desktop.Tests --filter ScreenshotTests
```

## Website

`docs/` is also the website: plain HTML, CSS and a small script, without a build step. Open `docs/index.html` in a browser to see
your changes.

## Make a release

1. Raise the version in `Directory.Build.props` and in `docs/index.html`, and give the section *Unreleased* in the changelog that number.
2. Install [Inno Setup 6](https://jrsoftware.org/isinfo.php) once: `winget install JRSoftware.InnoSetup`.
3. Run the tests, then build the files:

   ```powershell
   powershell -ExecutionPolicy Bypass -File installer/build.ps1
   ```

4. On GitHub, open **Releases › Draft a new release**, create the tag `v` plus the version, and add the three files from
   `artifacts/release`. Keep their names: the website links to them.

## Pull requests

Keep them small, with one topic each. Describe the problem, the solution and how you checked it. Change the documentation together with
the behaviour, and add a line to [CHANGELOG.md](CHANGELOG.md).

By contributing you agree that your work is published under the [MIT licence](LICENSE).
