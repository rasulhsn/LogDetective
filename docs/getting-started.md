# Getting started

This page takes you from an empty computer to the first answer. It needs about ten minutes.

## 1. Requirements

- Windows 10 or Windows 11, 64 bit
- Several hundred megabytes of free memory when a search returns 200,000 records

## 2. Install

Download one of these files from the [release page](https://github.com/rasulhsn/LogDetective/releases/latest):

- **LogDetective-Setup.exe** installs the application for your user account, without administrator rights. Run a newer setup to
  update; your data and settings stay.
- **LogDetective-Portable.exe** runs without being installed. Its data is stored in the same place as that of the installed version.

The files are not signed yet, so Windows may warn about an unknown publisher. Compare the checksum first:

```powershell
Get-FileHash LogDetective-Setup.exe
```

If it is the one in `SHA256SUMS.txt`, choose **More info** and **Run anyway**.

To remove the application, use **Settings › Apps** in Windows. Your workspaces stay in `%LOCALAPPDATA%\LogDetective`; delete that
folder if you no longer need them.

### Or build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/rasulhsn/LogDetective.git
cd LogDetective
dotnet run --project src/LogDetective.Desktop -c Release
```

To get a single file that also runs on computers without .NET:

```powershell
dotnet publish src/LogDetective.Desktop -c Release -r win-x64 --self-contained `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Copy `publish\LogDetective.exe` wherever you like.

### Command line

| Argument | Effect |
|---|---|
| paths of files or folders | Opens them as one source at the start |
| `--no-plugins` | Starts once without plugins, for example when a plugin prevents the start |

## 3. Open logs

Do one of these:

- drag files, a folder or an archive onto the window;
- press **Ctrl+O** for files or **Ctrl+Shift+O** for a folder;
- open **Sources** (**Ctrl+4**) and choose **Add source** for a database, a log server, containers or the Windows Event Log;
- choose **Add remote files…** on the same page for log files on a server that you reach over SSH. You need its address, a user
  name, and a password or key. The first time, compare the fingerprint of the server before you trust it; see
  [remote files](remote-files.md#verify-the-server).

The format, the encoding and rotated files are detected. If the result looks wrong, see [formats.md](formats.md).

## 4. Find the problem

1. Press **F5**. All records of the ticked sources appear in one order of time.
2. Press **Errors only**, or type a part of the message and press **Enter**.
3. Select a record. The panel below shows its fields, the original text, the JSON and the exception.
4. Right-click it and choose **Filter by this record's identifier**. You now see one request through all services.

## 5. Understand it

| Question | Page |
|---|---|
| Which errors are there, and since when? | **Error Analysis** (Ctrl+2) |
| What did this request do, and where was the time lost? | **Investigate** (Ctrl+I) |
| Is anything else unusual? | **Findings** (Ctrl+J) |
| Why does an answer come before its question? | **Clock Analysis** (Ctrl+L) |
| Which orders never got an answer? | **Patterns** (Ctrl+9) or an LDQL `SEQUENCE` query |

These pages work on the records that the last search loaded. Reset the filters before you open them, so that they see the
whole picture.

Did something you needed not appear in the logs? **Log Quality** (Ctrl+Q) reads the ticked sources itself and shows what to
improve before the next incident; see [Log quality](log-quality.md).

## 6. Keep the result

Tick the findings that matter, open **Report** (Ctrl+R) and save a PDF or HTML file. The report states every reason why
the data may be incomplete. Sensitive values are hidden in it by default.

Next: the [user guide](user-guide.md) explains each page.
