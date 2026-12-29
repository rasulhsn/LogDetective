# Remote files over SSH/SFTP

Read log files on a server without downloading them first. Log Detective asks for the parts it needs, usually the end of a file,
and treats them like local logs: search, LDQL, correlation, visualizations, findings and reports work the same way.

Only SFTP is used. There is no shell, no command is run on the server, and nothing there is written, renamed or deleted.

## Add remote files

Open **Sources** (`Ctrl+4`) and choose **Add remote files…**. The wizard has five steps.

1. **Connection.** Host name or IP address, port (22 unless changed) and user name. A directory to start in is optional. Under
   *Timeout and reconnecting* you set the connection timeout, the keep-alive interval and how a lost connection is made again.
2. **Authentication.** A password, a private key (OpenSSH, PEM or PuTTY format, with or without a passphrase) or an SSH agent
   (the OpenSSH agent of Windows, or Pageant). **Test connection** tries it without leaving the step.
3. **Host verification.** See below.
4. **Files.** Tick files or directories. What you tick stays chosen while you look into other directories.
5. **Reading options.** How much of the files is read, and what that transfers.

The connection is saved after it worked for the first time and can be used by several sources. **Browse server…** on the Sources
page opens the wizard again at the files of an existing source.

## Verify the server

The first time you connect, the wizard shows the fingerprint of the server's key. Compare it with the one the administrator gives
you, or print it on the server itself:

    ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub

Then tick the confirmation and choose **Trust this server and connect**. Your password is not sent before that.

If a server you trusted shows **another key**, the connection stops, whether you search, browse or follow a file. The wizard shows
both fingerprints. The server may have been installed again; somebody may also have placed a computer between you and it. Ask before
you trust the new key. **Settings › Remote servers** lists the trusted servers, and **Forget…** removes one.

There is no setting that switches this check off.

## Browse

| Do this | With |
|---|---|
| Open a directory, or tick a file | double click or `Enter` |
| Tick the selected rows | `Space` |
| Back, forward, up | `Alt+←`, `Alt+→`, `Alt+↑` |
| Refresh | `F5` |
| Go to a path | type it in the address box and press `Enter` |
| Keep a directory | the star; favourites and recent directories are listed on the left |

The filter takes a part of a name (`worker`) or a pattern (`app-*.log`). Selecting a file shows its last 16 KB, or the first lines of
a `.gz` file. A directory you may not read is reported, and the list stays where it was. Symbolic links are followed; a link that
leads back to a directory above it is visited once.

A ticked directory stands for the log files in it, as many levels deep and as many files as you allow under *Reading options*.

## Choose how much is read

| Read | Transfers |
|---|---|
| The last lines of every file (10,000 unless changed) | about as much as these lines need |
| The last megabytes of every file | that amount |
| Complete files | all of them, for every search |

The wizard says how much that will be before you add the source. Two kinds of files cannot be entered in the middle:

- **`.gz` files** are always transferred completely, even to show their end.
- **`.zip` files** and JSON arrays are read from the beginning, and only their end is kept.

A search that read only a part says so: the source is marked *Read in part*, and every page that uses the result repeats it. A time
range cannot find records outside the part that was read. To search everything, choose *Complete files*.

**Keep transferred parts on this computer** makes the next search faster, because unchanged parts are not transferred again. The
copies take up to 512 MB, are not encrypted, and can be deleted under **Settings › Remote servers**.

A bandwidth limit applies to one source. The chunk size is the amount asked for at a time; a smaller one reacts faster on a slow line.

## Follow files live

**Live tail** in the Log Explorer follows remote files too. New lines are asked for every second; when nothing happens the interval
grows, up to 15 seconds. Both can be changed. Up to 32 files of one source are followed at the same time, newest first.

| What happens at the server | What Log Detective does |
|---|---|
| The file is rotated | Reads the old file to its end, then continues with the new one |
| The file is emptied and written again | Starts at its beginning and marks that lines may be missing |
| The file is deleted | Waits for it to appear again |
| The connection is lost | Connects again with growing pauses, finds its place by comparing the content, and continues |
| The old content cannot be found again | Marks a gap or a possible repetition |

SFTP does not tell which file is which, so a rotation is recognized by comparing the text before the last read position, not by
the name or a file number. When that is not conclusive, a yellow list above the records names the time and the reason. Such a mark
is a warning, not a proof that something was lost.

**Pause** stops the view, not the server: lines written in the meantime appear when you resume. If the server cannot be reached until
the attempts are used up, the source shows *Failed*.

While a remote source is read, **Sources** shows its state, the file, the amount and speed of the transfer, the last answer of the
server, and every reason why data may be incomplete.

## Where things are kept

| What | Where |
|---|---|
| Connections, favourites, recent directories | The database on this computer, not in the workspace |
| Passwords and passphrases | Encrypted for your Windows account, or only in memory if you do not tick *Keep it on this computer* |
| Private keys | Stay where they are; only the path is saved |
| Trusted servers | The database, protected against changes from outside the application |

An exported workspace contains the paths and the name of the connection, but no host name, user name or secret. On another
computer, choose or add a connection there.

## When it does not work

| Message | Reason |
|---|---|
| The server refused the user name or password | One of them is wrong, or the account may not log in with a password. Try a key |
| The server refused the private key for this user | The public part of the key is not in the `authorized_keys` of the account |
| No SSH agent with a key was found | Start the *OpenSSH Authentication Agent* service or Pageant, and add a key with `ssh-add` |
| The private key is protected | Enter its passphrase in step 2 |
| The server accepted the login but does not offer SFTP | The administrator has to allow the SFTP subsystem for the account |
| The connection of this source does not exist on this computer | The workspace came from elsewhere. Open the source and choose a connection |

## Limits

- Only SFTP. FTP, SCP, jump hosts and cloud storage are not supported.
- Remote files get no search index, so *Complete files* reads all of them for every search.
- File names that contain `|` cannot be added.
- The clock of the server does not matter for reading, but may matter for analysis: see [Clock analysis](clock-analysis.md).
