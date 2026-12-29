# Measurements

Audience: engineers who change the reading, index or analysis code.

Measured on 27 to 29 December 2026 with 16 logical processors, .NET 10.0.16 and generated files. The files have 100 MB unless
another size is named. Compare numbers only with a run on the same computer.

```powershell
# files, index, LDQL and engines; the argument is the size of each file in MB
dotnet run -c Release --project benchmarks/LogDetective.Benchmarks -- 100

# log quality; the arguments are sizes in MB
dotnet run -c Release --project benchmarks/LogDetective.Benchmarks -- quality 100 1024 3072

# reaction of the window
$env:LOGDETECTIVE_BENCHMARK = "$PWD\ui.txt"
dotnet test tests/LogDetective.Desktop.Tests -c Release --filter ResponsivenessTests

# transfer of remote files
$env:LOGDETECTIVE_BENCHMARK = "$PWD\sftp.txt"
dotnet test tests/LogDetective.Infrastructure.Tests -c Release --filter TransferMeasurement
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

## Log quality

JSON files, all 112 rules, profile *General Purpose*. Each file was read once before the analysis.

| File | Records | Way of reading | Time | Throughput | First result | Largest working set |
|---|---:|---|---:|---:|---:|---:|
| 100 MB | 413,504 | full analysis | 9.3 s | 10.7 MB/s | 3.3 s | 302 MB |
| 100 MB | 413,504 | sample of 10 % | 4.5 s | 22.3 MB/s | 3.2 s | 285 MB |
| 1 GB | 4,200,952 | full analysis | 57.0 s | 17.9 MB/s | 3.2 s | 357 MB |
| 1 GB | 4,200,952 | sample of 10 % | 32.4 s | 31.7 MB/s | 3.0 s | 303 MB |
| 3 GB | 12,553,408 | full analysis | 165.4 s | 18.6 MB/s | 3.1 s | 343 MB |
| 3 GB | 12,553,408 | sample of 10 % | 96.9 s | 31.7 MB/s | 3.0 s | 304 MB |

- Reading the 3 GB file for the first time without any analysis took 104.2 s and 225 MB. The quality analysis therefore needs about
  1.6 times as long as reading.
- **The memory does not grow with the size of the file.** The working set counts everything the process uses, including the runtime.
- A quick scan of 20,000 records takes 0.7 to 0.8 s, whatever the size of the file.
- **Stop** ends a running analysis after 14 to 20 ms.
- Results appear for the first time after 3 s because previews are calculated every 3 s.

## Remote files

A file of 100 MB with 2,000,000 records, read over SSH from a server on the same computer. The network is therefore not part of the
times; the transferred amount is what counts on a real line.

| Reading | Time | Transferred |
|---|---:|---:|
| Complete file | 7.1 s | 100.6 MB |
| The last 10,000 lines | below 0.1 s | 1.9 MB |
| Complete file with local copies, first time | 6.3 s | 100.3 MB |
| The same again | 4.5 s | below 0.1 MB |
| The same after 10,000 new lines | 4.2 s | 0.6 MB |

## Reaction of the window

Measured on 29 December 2026. An input message is sent every 10 ms while the application works on 200,000 records.

| Action | Duration | 95 % of inputs wait at most | Longest wait |
|---|---:|---:|---:|
| Search in the explorer | 9.0 s | 14 ms | 126 ms |
| Investigate | 7.1 s | 0 ms | 168 ms |
| Findings, all checks | 4.6 s | 0 ms | 52 ms |
| Log quality, full analysis with results while it runs | 8.2 s | 8 ms | 321 ms |
| Log quality, every section opened once | 0.7 s | 78 ms | 78 ms |

The first run of this measurement showed a pause of 3.9 s on the Investigate page, because the map, the timeline and the
replay were computed on the UI thread. They are now computed in the background.

In the explorer, records arrive in the grid while the search runs. Adding them in one step instead was tried and is
slower (13 s), because the grid then builds its rows again for every batch.
