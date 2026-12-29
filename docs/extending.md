# Extending Log Detective

There are three ways, from easy to powerful. Take the first one that solves your problem.

| I want to… | Way | Code |
|---|---|---|
| read an unusual text, JSON or XML format | [Parser profile](formats.md#parser-profiles-your-own-format-without-code) | none |
| calculate a field, relate records, add a check | [Definitions](#definitions-without-code) | an expression or a query |
| add a kind of source, a binary format or a complex check | [Plugin](#your-first-plugin) | a .NET class library |
| change the application itself | [Built-in connector](#a-connector-inside-the-application), [Contributing](../CONTRIBUTING.md) | a pull request |

## Definitions without code

Open **Definitions** (**Ctrl+0**). Everything there belongs to the workspace and can be exported for colleagues.

### Virtual field

A name for an expression. It can be used in searches with LDQL, in checks and in other pages like any other field.

| Name | Expression |
|---|---|
| `order_number` | `regex_extract(message, "OrderId[=: ]+(\w+)")` |
| `is_slow` | `ms(elapsed) > 500ms` |
| `team` | `if(service STARTS WITH "pay", "Payments", "Shop")` |

### Correlation rule

Says when records belong together although they share no trace ID, for example the same order number within one minute.
You choose the fields that must be equal, the longest time between the records, and whether the relationship counts as
*confirmed* or *inferred*. A rule that uses time alone cannot be written, because it would only be a guess.

### Detection rule

An LDQL query. Every row becomes a finding on the **Findings** page:

```sql
FROM all_sources
WHERE message CONTAINS "circuit breaker opened"
GROUP BY service
WHERE count >= 3
```

## Your first plugin

A plugin is a .NET 10 class library. It can add **connectors** (sources), **parsers** (file formats), **detectors** (checks) and
**quality rules** (checks of how well the logs are written).
The repository contains a complete one with one of each: [samples/Sample.Plugin](../samples/Sample.Plugin). All C# examples
below come from it.

### 1. Create the project

Clone this repository next to your project and reference the contracts:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>Contoso.Benches</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\LogDetective\src\LogDetective.Application\LogDetective.Application.csproj"
                      Private="false" ExcludeAssets="runtime" />
  </ItemGroup>
</Project>
```

`Private="false"` matters: the application supplies the `LogDetective.*` assemblies, so they must not be copied next to the
plugin.

### 2. Write the entry point

One public class with a constructor without parameters:

<!-- samples/Sample.Plugin/SamplePlugin.cs -->
```csharp
public sealed class SamplePlugin : ILogDetectivePlugin
{
    /// <summary>The folder name of the plugin; every id begins with it.</summary>
    internal const string Id = "Sample.Plugin";

    public string Name => "Sample plugin";

    public string Description => "Reads logfmt files, lists the processes of this computer, checks for missing heartbeats and for SQL in messages.";

    public int ContractVersion => PluginContract.Version;

    public void Register(IPluginRegistry registry)
    {
        registry.AddParsers(new LogfmtParserProvider());
        registry.AddConnector(new ProcessConnector());
        registry.AddDetector(new HeartbeatDetector());
        registry.AddQualityRule(SqlTextRule.Create());
    }
}
```

The id of the plugin is the name of its folder and must contain a dot. Every id that the plugin adds begins with it, such as
`Sample.Plugin.logfmt`, so plugins cannot collide.

### 3. Install and allow it

```powershell
dotnet build samples/Sample.Plugin -c Release
$target = "$env:LOCALAPPDATA\LogDetective\plugins\Sample.Plugin"
New-Item -ItemType Directory -Force $target
Copy-Item samples\Sample.Plugin\bin\Release\net10.0\Sample.Plugin.dll $target
```

Copy only the plugin and its own dependencies. The build also puts `LogDetective.Domain.dll` into the output folder; leave it there.

Start Log Detective, open **Settings › Plugins**, press **Allow…**, and start the application again. After every new build you
must allow the plugin again, because its files have changed.

If a plugin prevents the start, begin once with `LogDetective.exe --no-plugins`.

## A connector for a new kind of source

A connector implements `ILogSourceConnector`:

| Member | Task |
|---|---|
| `ProviderId`, `DisplayName` | The unique id and the name in **Add source** |
| `SourceType` | `LogSourceType.Plugin` |
| `Capabilities` | What the source filters by itself |
| `ValidateConfiguration` | Lists mistakes in the settings; an empty list means it can be used |
| `TestConnectionAsync` | Runs for the **Test connection** button |
| `GetMetadataAsync` | Short description of the source |
| `QueryAsync` | Delivers the records one by one |

Also implement `IConfigurableConnector`, and the application draws the settings form for you:

<!-- samples/Sample.Plugin/ProcessConnector.cs -->
```csharp
    public IReadOnlyList<SettingDescriptor> Settings { get; } =
        [new SettingDescriptor { Key = NameContains, Label = "Name contains", Placeholder = "all processes" }];
```

`SettingDescriptor.Kind` offers text, several lines, number, check box, choice, secret and more. `VisibleWhen` shows a setting
only for certain values of another one. Implement `IConnectorDiscovery` to fill the **Browse…** list.

**The rule for `QueryAsync`: return too much rather than too little.** The application checks every condition again. Too many
records are slow; a missing record makes the answer wrong. So begin with no capabilities:

<!-- samples/Sample.Plugin/ProcessConnector.cs -->
```csharp
    public LogSourceCapabilities Capabilities { get; } = new() { IsLocal = true };
```

Then add them one at a time, only when the source really applies the condition:

| Capability | Promise |
|---|---|
| `SupportsTimeFiltering` | `query.From` and `query.To` are applied |
| `SupportsSeverityFiltering` | `query.Severities` is applied |
| `SupportsFullTextSearch` | `query.SearchText` is applied |
| `SupportsSubstringSearch` | The text search also finds parts of words |
| `SupportsIdentifierSearch` | `query.CorrelationValue` is compared with trace, span and correlation ID |
| `DefaultLookback` | How far back a search goes when the user gives no time range. Set it for every remote source |

More advice:

- Yield records while you read them; do not collect them in a list first.
- Pass on the `CancellationToken`. A search can be cancelled at any time.
- Throw `LogSourceException` with a message that tells the user what to do. Only this source fails; the others continue.
- `RecordId` must be the same for the same record in every search. Bookmarks depend on it.
- Leave `Timestamp` empty when the record has none. Never invent one.
- Read passwords with `registry.Secrets.GetAsync(configuration.CredentialReference, …)`. Do not put them into settings.

For **live tail**, also implement `ILiveTailConnector` and set `SupportsLiveTail`. `TailAsync` yields a `TailRecord` for each
record and a `TailNotice` for events such as a rotated file.

## A parser for a file format

First try a [parser profile](formats.md#parser-profiles-your-own-format-without-code). For everything else, implement
`IRecordParser` and offer it through an `IRecordParserProvider`:

<!-- samples/Sample.Plugin/LogfmtParser.cs -->
```csharp
public sealed class LogfmtParserProvider : IRecordParserProvider
{
    public IReadOnlyList<ParserDescriptor> Available { get; } = [new(LogfmtParser.ParserId, "logfmt (key=value)")];

    public IRecordParser? TryCreate(ParserRequest request) => request.Format.ParserId == LogfmtParser.ParserId ? new LogfmtParser() : null;
}
```

| Member | Task |
|---|---|
| `IsRecordStart(line)` | `false` joins the line to the current record, such as a line of a stack trace |
| `Parse(record, context)` | Makes the `LogEntry`; `null` for lines without log data, such as a header |
| `Header`, `ReadHeader` | Optional. State that is needed to continue in the middle of a file. With it, large files can be indexed |
| `Revision` | Optional. Change it when the parser reads the same text differently, so old indexes are not used |

The application opens files, unpacks archives, detects the encoding and joins rotated files. The parser only sees lines. Users
choose it as the **Format** of a file source.

Keep `RawRecord`, and describe what could not be read in `ParseDiagnostic`; the record is then marked as malformed.

## A check for the Findings page

Implement `IDetector`. The settings appear on the page without further work:

<!-- samples/Sample.Plugin/HeartbeatDetector.cs -->
```csharp
    public IReadOnlyList<DetectorSetting> Settings { get; } =
    [
        new("match", "Heartbeat messages", DetectorSettingKind.Expression, "message CONTAINS 'heartbeat'", "LDQL condition that selects the regular messages."),
        new("pause", "Longest allowed pause", DetectorSettingKind.Duration, "1m", "A longer pause is reported."),
    ];
```

`Detect` receives the loaded records and returns findings:

<!-- samples/Sample.Plugin/HeartbeatDetector.cs -->
```csharp
                    yield return new Finding(
                        $"No heartbeat of {service.Key} for {pause.TotalSeconds.ToString("N0", CultureInfo.InvariantCulture)} s",
                        "The service may have been stopped, or its records may be missing from the source.",
                        FindingSeverity.Warning, FindingBasis.Observed) { Service = service.Key }.WithEvidence([before, after]);
```

- `input.Dated` holds the records with a time, in order. `input.Transactions` holds the related records.
- The same records must always give the same findings: no random numbers, no current time.
- State the basis honestly: `Observed` only for what the records say directly, otherwise the statistical or suspected one.
- Attach the records as evidence, so the user can check the finding.

## A rule for the log quality analysis

A detector looks for problems of a system. A quality rule looks for problems of its *logs*, and its result counts in the score.
A rule consists of its description and one function:

<!-- samples/Sample.Plugin/SqlTextRule.cs -->
```csharp
    public static ILogQualityRule Create() => QualityRule.ForRecords(
        new QualityRuleInfo
        {
            Id = SamplePlugin.Id + ".sql-text",
            Title = "SQL statement in the message",
            Description = "Messages that begin with a complete SQL statement.",
            Category = QualityCategory.Noise,
            Severity = QualitySeverity.Low,
            Applicability = "Records with a message.",
            Impact = "Every statement becomes its own message, so equal events cannot be counted together.",
            Recommendation = "Write the name of the query and its duration, and the statement only at Debug level.",
            Verification = "The share of messages that begin with a statement is counted again.",
            Limit = 20,
        },
        record => record.Entry.Body is not { Length: > 0 } message
            ? RuleVerdict.NotApplicable
            : RuleVerdict.Of(!Beginnings.Any(b => message.StartsWith(b, StringComparison.OrdinalIgnoreCase)), "SQL statement"));
```

- `RuleVerdict.NotApplicable` means that the rule is not about a record; such records do not count. Use
  `RuleVerdict.Unknown` when a record belongs to the rule but does not contain what is needed to judge it.
- The function runs on several threads at once and may depend only on the record.
- `Limit` is the affected share, in percent, from which on the rule scores 0. Users can change it in a profile.
- The note (`"SQL statement"`) is shown with the finding. Never put values of the record into it.
- For rules that compare records with each other, implement `ILogQualityRule` and use `JudgeInOrder`, `Share` and `Finish` of
  the context. The built-in rules in `src/LogDetective.Application/Quality/Rules` use the same contracts.

## A connector inside the application

To contribute a source to Log Detective itself:

1. Add a folder to `src/LogDetective.Infrastructure` with the connector, as described above.
2. Add a value to `LogSourceType`, and register the connector with `AddConnector<…>` in
   [InfrastructureServiceCollectionExtensions.cs](../src/LogDetective.Infrastructure/DependencyInjection/InfrastructureServiceCollectionExtensions.cs).
   No page needs to be changed.
3. Translate the query in a function of its own and test it without a server.
4. Add the source to the contract in `tests/LogDetective.Integration.Tests`. It runs about 40 searches against a real server and
   compares them with the same searches done locally. This is where wrong promises in `Capabilities` come to light.
5. Describe the source in [sources.md](sources.md).

A new check is a class in `src/LogDetective.Application/Detection` plus one line in
[DependencyInjection.cs](../src/LogDetective.Application/DependencyInjection.cs).

## Safety

A plugin runs with all rights of the user. There is no sandbox. The application therefore loads nothing by itself, remembers the
SHA-256 of all files of an allowed plugin, and asks again when one of them changes. Install only plugins you trust.
