using System.IO;
using System.Text;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>
/// The files of the test server. They live in memory and behave like files on a Unix server: whoever has a file open keeps
/// that file, whatever happens to its name. That is what rotation tests need, and what Windows does not allow on disk.
/// </summary>
internal sealed class VirtualFiles
{
    private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal) { ["/"] = new DirectoryNode() };
    private readonly Lock _lock = new();

    public abstract class Node
    {
        public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.UtcNow;

        public bool IsDenied { get; set; }
    }

    public sealed class DirectoryNode : Node;

    public sealed class LinkNode(string target) : Node
    {
        public string Target => target;
    }

    public sealed class FileNode : Node
    {
        private readonly Lock _lock = new();
        private MemoryStream _content = new();

        /// <summary>Serves a file on disk instead of memory, for large ones.</summary>
        public string? DiskPath { get; init; }

        public long Length
        {
            get
            {
                lock (_lock)
                {
                    return DiskPath is null ? _content.Length : new FileInfo(DiskPath).Length;
                }
            }
        }

        public void Append(byte[] bytes)
        {
            lock (_lock)
            {
                _content.Seek(0, SeekOrigin.End);
                _content.Write(bytes);
                ModifiedAt = DateTimeOffset.UtcNow;
            }
        }

        public void Truncate()
        {
            lock (_lock)
            {
                _content = new MemoryStream();
                ModifiedAt = DateTimeOffset.UtcNow;
            }
        }

        public byte[] ToArray()
        {
            lock (_lock)
            {
                return _content.ToArray();
            }
        }

        public int Read(long offset, byte[] buffer)
        {
            if (DiskPath is not null)
            {
                using var disk = new FileStream(DiskPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                disk.Seek(offset, SeekOrigin.Begin);
                return disk.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            }

            lock (_lock)
            {
                _content.Seek(offset, SeekOrigin.Begin);
                return _content.Read(buffer);
            }
        }
    }

    public FileNode Write(string path, string text, Encoding? encoding = null) => Write(path, (encoding ?? new UTF8Encoding(false)).GetBytes(text));

    public FileNode Write(string path, byte[] bytes)
    {
        var file = new FileNode();
        file.Append(bytes);
        Set(path, file);
        return file;
    }

    public void Append(string path, string text) => ((FileNode)Get(path)!).Append(Encoding.UTF8.GetBytes(text));

    public void Set(string path, Node node)
    {
        lock (_lock)
        {
            for (var i = path.IndexOf('/', 1); i > 0; i = path.IndexOf('/', i + 1))
            {
                _nodes.TryAdd(path[..i], new DirectoryNode());
            }

            _nodes[path] = node;
        }
    }

    public void Move(string from, string to)
    {
        lock (_lock)
        {
            _nodes.Remove(from, out var node);
            _nodes[to] = node!;
        }
    }

    public void Delete(string path)
    {
        lock (_lock)
        {
            _nodes.Remove(path);
        }
    }

    /// <summary>The node at a path, with the links in every part of it followed.</summary>
    public (string Path, Node? Node) Resolve(string path, bool followLast = true)
    {
        lock (_lock)
        {
            var current = string.Empty;
            var parts = new Queue<string>(path.Split('/', StringSplitOptions.RemoveEmptyEntries));
            for (var links = 0; parts.TryDequeue(out var part);)
            {
                current += "/" + part;
                if (_nodes.GetValueOrDefault(current) is LinkNode link && (followLast || parts.Count > 0))
                {
                    if (++links > 40)
                    {
                        return (path, null);
                    }

                    parts = new Queue<string>([.. link.Target.Split('/', StringSplitOptions.RemoveEmptyEntries), .. parts]);
                    current = string.Empty;
                }
            }

            current = current.Length == 0 ? "/" : current;
            return (current, _nodes.GetValueOrDefault(current));
        }
    }

    public Node? Get(string path) => Resolve(path).Node;

    public List<(string Name, Node Node)> List(string directory)
    {
        lock (_lock)
        {
            var prefix = directory == "/" ? "/" : directory + "/";
            return [.. _nodes.Where(n => n.Key.Length > prefix.Length && n.Key.StartsWith(prefix, StringComparison.Ordinal) && !n.Key[prefix.Length..].Contains('/'))
                .Select(n => (n.Key[prefix.Length..], n.Value))];
        }
    }
}
