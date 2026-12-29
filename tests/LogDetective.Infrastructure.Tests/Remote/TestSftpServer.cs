using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.Events;
using Microsoft.DevTunnels.Ssh.Messages;
using Microsoft.DevTunnels.Ssh.Tcp;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>
/// An SSH server with SFTP inside the test process, listening on this computer only. SSH itself comes from a library; the
/// small part of SFTP that a reader needs is written here, which makes it possible to interrupt, slow down and refuse.
/// Requests that would change something are refused and remembered.
/// </summary>
internal sealed class TestSftpServer : IDisposable
{
    public const string User = "reader";
    public const string Password = "correct horse battery staple";

    private SshServer? _server;
    private readonly ConcurrentDictionary<SshServerSession, byte> _sessions = new();

    public TestSftpServer(IKeyPair? hostKey = null, int? port = null)
    {
        HostKey = hostKey ?? SshAlgorithms.PublicKey.ECDsaSha2Nistp256.GenerateKeyPair();
        Port = port ?? FreePort();
        Start();
    }

    public VirtualFiles Files { get; } = new();

    public IKeyPair HostKey { get; private set; }

    public int Port { get; }

    /// <summary>Keys that may log in as <see cref="User"/>.</summary>
    public List<IKeyPair> AllowedKeys { get; } = [];

    /// <summary>The same for keys that are only known by their public part.</summary>
    public List<byte[]> AllowedKeyBytes { get; } = [];

    /// <summary>Requests that would have changed something, and requests for a shell or a command.</summary>
    public ConcurrentQueue<string> Forbidden { get; } = new();

    public long BytesSent;

    public int Logins;

    /// <summary>Largest number of requests that were being answered at once is not limited by the server; this counts open files.</summary>
    public int OpenHandles;

    /// <summary>Ends the connection once after this many bytes of file content were sent. 0 is off.</summary>
    public long DropAfterBytes;

    public TimeSpan Delay { get; set; }

    /// <summary>While true, requests are received but never answered.</summary>
    public bool IsSilent { get; set; }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public void Start()
    {
        var configuration = new SshSessionConfiguration();
        configuration.AuthenticationMethods.Clear();
        configuration.AuthenticationMethods.Add(AuthenticationMethods.Password);
        configuration.AuthenticationMethods.Add(AuthenticationMethods.PublicKey);
        var server = new SshServer(configuration, new TraceSource("test")) { Credentials = new SshServerCredentials(HostKey) };
        server.SessionAuthenticating += (_, e) => e.AuthenticationTask = Task.FromResult(Authenticate(e));
        server.SessionOpened += (_, session) =>
        {
            _sessions[session] = 0;
            session.Closed += (_, _) => _sessions.TryRemove(session, out byte _);
        };
        server.ChannelRequest += (sender, e) =>
        {
            e.IsAuthorized = e.RequestType == "subsystem";
            if (e.IsAuthorized)
            {
                _ = Task.Run(() => ServeAsync((SshChannel)sender!));
            }
            else
            {
                Forbidden.Enqueue(e.RequestType);
            }
        };
        _server = server;
        _ = server.AcceptSessionsAsync(Port, IPAddress.Loopback);
    }

    public void Stop()
    {
        _server?.Dispose();
        _server = null;
        DropConnections();
    }

    /// <summary>Starts again with another identity, as after a new installation.</summary>
    public void RestartWithNewKey()
    {
        Stop();
        HostKey = SshAlgorithms.PublicKey.ECDsaSha2Nistp256.GenerateKeyPair();
        Start();
    }

    public void DropConnections()
    {
        foreach (var session in _sessions.Keys)
        {
            session.Dispose();
        }
    }

    public void Dispose() => Stop();

    private ClaimsPrincipal? Authenticate(SshAuthenticatingEventArgs e)
    {
        var allowed = e.Username == User && e.AuthenticationType switch
        {
            SshAuthenticationType.ClientPassword => e.Password == Password,
            SshAuthenticationType.ClientPublicKey or SshAuthenticationType.ClientPublicKeyQuery =>
                AllowedKeys.Select(k => k.GetPublicKeyBytes(k.KeyAlgorithmName).ToArray()).Concat(AllowedKeyBytes)
                    .Any(k => k.AsSpan().SequenceEqual(e.PublicKey!.GetPublicKeyBytes(e.PublicKey.KeyAlgorithmName).ToArray())),
            _ => false,
        };
        if (allowed && e.AuthenticationType is not SshAuthenticationType.ClientPublicKeyQuery)
        {
            Interlocked.Increment(ref Logins);
        }

        return allowed ? new ClaimsPrincipal() : null;
    }

    private async Task ServeAsync(SshChannel channel)
    {
        var handles = new Dictionary<int, object>();
        try
        {
            using var stream = new SshStream(channel);
            var next = 0;
            var header = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(header);
                var request = new byte[BinaryPrimitives.ReadInt32BigEndian(header)];
                await stream.ReadExactlyAsync(request);
                while (IsSilent)
                {
                    await Task.Delay(20);
                }

                if (Delay > TimeSpan.Zero)
                {
                    await Task.Delay(Delay);
                }

                var reply = Answer(request, handles, ref next);
                await stream.WriteAsync(reply);
                if (DropAfterBytes > 0 && Interlocked.Read(ref BytesSent) >= DropAfterBytes)
                {
                    DropAfterBytes = 0;
                    channel.Session.Dispose();
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ObjectDisposedException or SshChannelException or SshConnectionException or InvalidOperationException)
        {
        }
        finally
        {
            Interlocked.Add(ref OpenHandles, -handles.Values.OfType<VirtualFiles.FileNode>().Count());
        }
    }

    private byte[] Answer(byte[] request, Dictionary<int, object> handles, ref int next)
    {
        var type = request[0];
        if (type == 1)
        {
            return new Reply(2).Int(3).Done();
        }

        var id = BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(1));
        var position = 5;
        switch (type)
        {
            case 3: // open
                var path = Text(request, ref position);
                if ((Int(request, ref position) & ~1) != 0)
                {
                    Forbidden.Enqueue("open for writing");
                    return Status(id, 3);
                }

                switch (Files.Get(path))
                {
                    case null: return Status(id, 2);
                    case { IsDenied: true }: return Status(id, 3);
                    case VirtualFiles.FileNode file:
                        handles[++next] = file;
                        Interlocked.Increment(ref OpenHandles);
                        return new Reply(102).Int(id).Int(4).Int(next).Done();
                    default: return Status(id, 4);
                }

            case 4: // close
                if (handles.Remove(Handle(request, ref position), out var closed) && closed is VirtualFiles.FileNode)
                {
                    Interlocked.Decrement(ref OpenHandles);
                }

                return Status(id, 0);
            case 5: // read
                var node = (VirtualFiles.FileNode)handles[Handle(request, ref position)];
                var offset = BinaryPrimitives.ReadInt64BigEndian(request.AsSpan(position));
                position += 8;
                var buffer = new byte[Math.Min(Int(request, ref position), 256 * 1024)];
                var read = offset >= node.Length ? 0 : node.Read(offset, buffer);
                Interlocked.Add(ref BytesSent, read);
                return read == 0 ? Status(id, 1) : new Reply(103).Int(id).Bytes(buffer.AsSpan(0, read)).Done();
            case 7: // lstat
                return Attributes(id, Files.Resolve(Text(request, ref position), followLast: false).Node);
            case 8: // fstat
                return Attributes(id, (VirtualFiles.Node)handles[Handle(request, ref position)]);
            case 17: // stat
                return Attributes(id, Files.Get(Text(request, ref position)));
            case 11: // opendir
                var (directory, found) = Files.Resolve(Text(request, ref position));
                switch (found)
                {
                    case null: return Status(id, 2);
                    case { IsDenied: true }: return Status(id, 3);
                    case not VirtualFiles.DirectoryNode: return Status(id, 4);
                }

                handles[++next] = new Queue<(string Name, VirtualFiles.Node Node)>(Files.List(directory));
                return new Reply(102).Int(id).Int(4).Int(next).Done();
            case 12: // readdir
                var entries = (Queue<(string Name, VirtualFiles.Node Node)>)handles[Handle(request, ref position)];
                if (entries.Count == 0)
                {
                    return Status(id, 1);
                }

                var count = Math.Min(entries.Count, 100);
                var names = new Reply(104).Int(id).Int(count);
                for (var i = 0; i < count; i++)
                {
                    var (name, entry) = entries.Dequeue();
                    Describe(names.Text(name).Text(name), entry);
                }

                return names.Done();
            case 16: // realpath
                var asked = Text(request, ref position);
                var real = asked is "." or "" ? "/home/reader" : Files.Resolve(asked).Path;
                return Describe(new Reply(104).Int(id).Int(1).Text(real).Text(real), new VirtualFiles.DirectoryNode()).Done();
            case 6 or 9 or 10 or 13 or 14 or 15 or 18 or 20:
                Forbidden.Enqueue($"request {type}");
                return Status(id, 3);
            default:
                return Status(id, 8);
        }
    }

    private static byte[] Attributes(int id, VirtualFiles.Node? node) => node is null ? Status(id, 2) : Describe(new Reply(105).Int(id), node).Done();

    private static Reply Describe(Reply reply, VirtualFiles.Node node)
    {
        var (mode, size) = node switch
        {
            VirtualFiles.DirectoryNode => (0x4000 | 0x1ED, 0L),
            VirtualFiles.LinkNode => (0xA000 | 0x1FF, 0L),
            _ => (0x8000 | 0x1A4, ((VirtualFiles.FileNode)node).Length),
        };
        var time = (int)node.ModifiedAt.ToUnixTimeSeconds();
        return reply.Int(1 | 2 | 4 | 8).Long(size).Int(1000).Int(1000).Int(mode).Int(time).Int(time);
    }

    private static byte[] Status(int id, int code) => new Reply(101).Int(id).Int(code).Text("status " + code).Text("en").Done();

    private static int Int(byte[] data, ref int position)
    {
        position += 4;
        return BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(position - 4));
    }

    private static string Text(byte[] data, ref int position)
    {
        var length = Int(data, ref position);
        position += length;
        return Encoding.UTF8.GetString(data, position - length, length);
    }

    private static int Handle(byte[] data, ref int position)
    {
        position += 4;
        return Int(data, ref position);
    }

    private sealed class Reply
    {
        private readonly MemoryStream _data = new();

        public Reply(byte type)
        {
            _data.Write(new byte[4]);
            _data.WriteByte(type);
        }

        public Reply Int(int value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            _data.Write(bytes);
            return this;
        }

        public Reply Long(long value) => Int((int)(value >> 32)).Int((int)value);

        public Reply Bytes(ReadOnlySpan<byte> value)
        {
            Int(value.Length);
            _data.Write(value);
            return this;
        }

        public Reply Text(string value) => Bytes(Encoding.UTF8.GetBytes(value));

        public byte[] Done()
        {
            var bytes = _data.ToArray();
            BinaryPrimitives.WriteInt32BigEndian(bytes, bytes.Length - 4);
            return bytes;
        }
    }
}
