using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using LogDetective.Application.Remote;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>Logging in with a key that only an SSH agent knows. The agent is a small one on a named pipe of this test.</summary>
public sealed class AgentTests : IAsyncDisposable
{
    private const string AgentVariable = "SSH_AUTH_SOCK";
    private readonly RemoteHost _host = new();
    private readonly string? _before = Environment.GetEnvironmentVariable(AgentVariable);
    private readonly CancellationTokenSource _stop = new();

    public async ValueTask DisposeAsync()
    {
        Environment.SetEnvironmentVariable(AgentVariable, _before);
        await _stop.CancelAsync();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task An_agent_signs_without_giving_its_key_away()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pipe = "logdetective-agent-" + Guid.NewGuid().ToString("N");
        var signed = 0;
        _ = Task.Run(() => RunAgentAsync(pipe, key, () => signed++));
        Environment.SetEnvironmentVariable(AgentVariable, pipe);
        _host.Server.AllowedKeyBytes.Add(PublicKey(key));
        var profile = await ProfileAsync();

        await using var files = await _host.Connections.ConnectAsync(profile, null, default);

        Assert.True(files.IsConnected);
        Assert.True(signed > 0);
    }

    [Fact]
    public async Task A_missing_agent_is_explained()
    {
        Environment.SetEnvironmentVariable(AgentVariable, "logdetective-no-agent-" + Guid.NewGuid().ToString("N"));

        var refused = await Assert.ThrowsAsync<RemoteException>(async () => await _host.Connections.ConnectAsync(await ProfileAsync(), null, default));

        Assert.Equal(RemoteErrorKind.AgentUnavailable, refused.Kind);
    }

    private async Task<RemoteConnectionProfile> ProfileAsync()
    {
        await _host.TrustAsync(_host.Profile());
        return _host.Profile(p => p with { Authentication = RemoteAuthentication.Agent });
    }

    private async Task RunAgentAsync(string name, ECDsa key, Action signed)
    {
        while (!_stop.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            await pipe.WaitForConnectionAsync(_stop.Token);
            try
            {
                while (true)
                {
                    var header = new byte[4];
                    await pipe.ReadExactlyAsync(header, _stop.Token);
                    var request = new byte[BinaryPrimitives.ReadInt32BigEndian(header)];
                    await pipe.ReadExactlyAsync(request, _stop.Token);
                    byte[] answer;
                    if (request[0] == 11)
                    {
                        answer = [12, .. Int(1), .. Text(PublicKey(key)), .. Text("test key"u8.ToArray())];
                    }
                    else
                    {
                        signed();
                        var position = 1;
                        Read(request, ref position);
                        var signature = key.SignData(Read(request, ref position), HashAlgorithmName.SHA256);
                        byte[] numbers = [.. Text(Positive(signature[..32])), .. Text(Positive(signature[32..]))];
                        answer = [14, .. Text([.. Text("ecdsa-sha2-nistp256"u8.ToArray()), .. Text(numbers)])];
                    }

                    await pipe.WriteAsync((byte[])[.. Int(answer.Length), .. answer], _stop.Token);
                }
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException)
            {
            }
        }
    }

    internal static byte[] PublicKey(ECDsa key)
    {
        var point = key.ExportParameters(false).Q;
        return [.. Text("ecdsa-sha2-nistp256"u8.ToArray()), .. Text("nistp256"u8.ToArray()), .. Text([4, .. point.X!, .. point.Y!])];
    }

    private static byte[] Positive(byte[] number)
    {
        var trimmed = number.SkipWhile(b => b == 0).ToArray();
        return trimmed.Length > 0 && trimmed[0] >= 0x80 ? [0, .. trimmed] : trimmed;
    }

    private static byte[] Int(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Text(byte[] value) => [.. Int(value.Length), .. value];

    private static byte[] Read(byte[] data, ref int position)
    {
        var length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(position));
        position += 4 + length;
        return data[(position - length)..position];
    }
}
