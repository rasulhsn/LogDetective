# Writing a plugin: rules in short

Audience: .NET developers. A tutorial with explained examples is in [extending.md](../extending.md).

A plugin is a .NET 10 class library. It can add **connectors** (sources), **parsers** (file formats), **detectors**
(checks on the Findings page) and **quality rules** (checks of the log quality analysis). [samples/Sample.Plugin](../../samples/Sample.Plugin) contains one of each.

Try the application's own means first: most text, JSON and XML formats need only a parser profile, and many checks can be
written as an LDQL rule. Both are created under *Definitions* without any code.

## Steps

1. Create a class library and reference `LogDetective.Application` with `Private="false"`, as the sample does. The
   application supplies the `LogDetective.*` and `Microsoft.Extensions.*` assemblies.
2. Add one public class that implements `ILogDetectivePlugin`:

   ```csharp
   public sealed class MyPlugin : ILogDetectivePlugin
   {
       public string Name => "My plugin";
       public string Description => "Reads the logs of our test benches.";
       public int ContractVersion => PluginContract.Version;

       public void Register(IPluginRegistry registry)
       {
           registry.AddConnector(new BenchConnector());
       }
   }
   ```

3. Choose an id that contains a dot, such as `Contoso.Benches`. The id of everything the plugin adds begins with it:
   `Contoso.Benches.connector`.
4. Copy the files to `%LOCALAPPDATA%\LogDetective\plugins\Contoso.Benches\`. The main file is `Contoso.Benches.dll`.
   Managed dependencies go into the same folder; subfolders and native libraries are ignored.
5. Start Log Detective, open *Settings › Plugins*, allow the plugin and start the application again.

## Rules

- **Connectors** implement `ILogSourceConnector`. Return every record that could match: the application checks all
  conditions again, so too many records are slow, but missing ones are wrong. Declare only capabilities that you really
  apply. Implement `IConfigurableConnector` to get a settings form, and `ILiveTailConnector` for a live view. Read
  passwords through `registry.Secrets`.
- **Parsers** are chosen by the user for a source. They do not take part in automatic detection.
- **Detectors** must be deterministic, and every finding must say whether it is observed, statistical or a suspicion.
- **Quality rules** implement `ILogQualityRule`, or use `QualityRule.ForRecords`. Raise `Version` when a rule judges the same
  records differently, so that old and new results are not compared by mistake. Notes must not contain values of a record.
- Honour the cancellation token. A connector that throws only fails its own source.

## Safety

A plugin runs with all rights of the user; there is no sandbox. The application therefore loads nothing by itself. It
remembers the SHA-256 of all files of an allowed plugin and asks again when one of them changes. If a plugin prevents the
start, begin once with `LogDetective.exe --no-plugins`.
