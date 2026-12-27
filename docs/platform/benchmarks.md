# Measurements

Audience: engineers who change the reading, index or analysis code.

Measured on 27 December 2026 with 16 logical processors, .NET 10.0.16 and generated files of 100 MB. Compare numbers only
with a run on the same computer.

```powershell
# files, index, LDQL and engines; the argument is the size of each file in MB
dotnet run -c Release --project benchmarks/LogDetective.Benchmarks -- 100

# reaction of the window
$env:LOGDETECTIVE_BENCHMARK = "$PWD\ui.txt"
dotnet test tests/LogDetective.Desktop.Tests -c Release --filter ResponsivenessTests
```

The data is generated from a fixed seed, so every run reads the same records.

## Searching a file

| Search | JSON, no index | JSON, indexed | Text, no index | Text, indexed |
|---|---:|---:|---:|---:|
| One trace | 2.51 s | 19 ms | | 28 ms |
| Rare text | 2.32 s | 19 ms | | 54 ms |
| One minute | 2.25 s | 90 ms | 3.47 s | 100 ms |
| All errors | 2.26 s | 1.00 s | | 2.19 s |
| Everything | 2.38 s | | 3.65 s | |

Empty cells were not measured. Errors gain less because they are spread over many blocks of the file.

The index takes 2.92 s (JSON) and 4.81 s (text) to build and uses 6.3 % of the size of the file. Extending it by 50,000
lines takes 0.4 s. Reading and searching never held more than 15 MB of managed memory, whatever the size of the result;
extending the index took up to 37 MB.

## Engines

| Work | Time | Peak managed memory |
|---|---:|---:|
| LDQL: group 413,504 records | 2.79 s | 17 MB |
| Relationships of 200,000 records, 25,000 transactions | 1.13 s | 427 MB |
| All ten checks on 200,000 records | 2.35 s | 467 MB |

The memory of the last two includes the 200,000 records themselves.

## Reaction of the window

Measured on 28 December 2026. An input message is sent every 10 ms while the application works on 200,000 records.

| Action | Duration | 95 % of inputs wait at most | Longest wait |
|---|---:|---:|---:|
| Search in the explorer | 6.9 s | 13 ms | 104 ms |
| Investigate | 5.1 s | 0 ms | 142 ms |
| Findings, all checks | 3.9 s | 0 ms | 45 ms |

The first run of this measurement showed a pause of 3.9 s on the Investigate page, because the map, the timeline and the
replay were computed on the UI thread. They are now computed in the background.

In the explorer, records arrive in the grid while the search runs. Adding them in one step instead was tried and is
slower (13 s), because the grid then builds its rows again for every batch.
