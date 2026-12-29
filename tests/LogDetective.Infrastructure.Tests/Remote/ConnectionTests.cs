using System.Net;
using System.Net.Sockets;
using LogDetective.Application.Abstractions;
using LogDetective.Application.Remote;
using LogDetective.Infrastructure.Sftp;
using LogDetective.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.Keys;

namespace LogDetective.Infrastructure.Tests.Remote;

/// <summary>Logging in and deciding whom to trust, against an SSH server in the test process.</summary>
public sealed class ConnectionTests : IAsyncDisposable
{
    private readonly RemoteHost _host = new();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private async Task<RemoteException> RefusedAsync(RemoteConnectionProfile profile, string? secret = TestSftpServer.Password) =>
        await Assert.ThrowsAsync<RemoteException>(() => _host.Connections.ConnectAsync(profile, secret, default));

    [Fact]
    public async Task Closing_the_application_closes_open_connections_and_does_not_wait_for_a_silent_server()
    {
        // The application disposes its services without waiting asynchronously, which only works when every service can do that.
        await using var other = new RemoteHost();
        var profile = await other.ConnectedProfileAsync();
        var pool = other.Get<RemoteSessionPool>();
        var lease = await pool.AcquireAsync(profile.Id, default);
        other.Server.IsSilent = true;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        other.DisposeServices();
        Assert.InRange(stopwatch.Elapsed.TotalSeconds, 0, 5);
        Assert.False(lease.Files.IsConnected);
    }

    [Fact]
    public async Task An_unknown_server_is_refused_until_the_user_trusts_it()
    {
        var profile = _host.Profile();

        var refused = await RefusedAsync(profile);

        Assert.Equal(RemoteErrorKind.HostKeyUnknown, refused.Kind);
        Assert.False(refused.IsTemporary);
        var review = refused.HostKey!;
        Assert.Equal(HostKeyVerdict.Unknown, review.Verdict);
        Assert.StartsWith("SHA256:", review.Offered.Fingerprint);
        Assert.Equal("ecdsa-sha2-nistp256", review.Offered.Algorithm);
        Assert.Null(review.Previous);
        Assert.Equal(0, _host.Server.Logins); // the password was not sent to a server that nobody confirmed

        await _host.Connections.TrustAsync(review, default);
        await using var files = await _host.Connections.ConnectAsync(profile, TestSftpServer.Password, default);
        Assert.True(files.IsConnected);
        Assert.Equal("/home/reader", files.HomeDirectory);
    }

    [Fact]
    public async Task The_fingerprint_is_the_one_that_OpenSSH_shows()
    {
        var refused = await RefusedAsync(_host.Profile());

        var key = _host.Server.HostKey.GetPublicKeyBytes(_host.Server.HostKey.KeyAlgorithmName).ToArray();
        Assert.Equal("SHA256:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(key)).TrimEnd('='), refused.HostKey!.Offered.Fingerprint);
    }

    [Fact]
    public async Task A_changed_server_key_blocks_the_connection_and_shows_both_fingerprints()
    {
        var profile = await _host.ConnectedProfileAsync();
        await using (await _host.Connections.ConnectAsync(profile.Id, default))
        {
        }

        var before = (await _host.Connections.GetTrustedHostsAsync(default)).Single().Trusted!;
        var logins = _host.Server.Logins;
        _host.Server.RestartWithNewKey();
        var refused = await Assert.ThrowsAsync<RemoteException>(() => _host.Connections.ConnectAsync(profile.Id, default));

        Assert.Equal(RemoteErrorKind.HostKeyChanged, refused.Kind);
        Assert.Equal(before.Key.Fingerprint, refused.HostKey!.Previous!.Key.Fingerprint);
        Assert.NotEqual(before.Key.Fingerprint, refused.HostKey.Offered.Fingerprint);
        Assert.Equal(logins, _host.Server.Logins);

        // Nothing changes by itself: it stays refused until the user decides.
        Assert.Equal(RemoteErrorKind.HostKeyChanged, (await RefusedAsync(profile)).Kind);
        await _host.Connections.TrustAsync(refused.HostKey, default);
        await using var files = await _host.Connections.ConnectAsync(profile.Id, default);
        Assert.True(files.IsConnected);
    }

    [Fact]
    public async Task A_trusted_host_entry_that_was_changed_outside_the_application_is_not_accepted()
    {
        var profile = await _host.ConnectedProfileAsync();
        var database = _host.Get<SqliteDatabase>();
        await using (var connection = await database.OpenAsync(default))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE trusted_hosts SET protected_entry = zeroblob(64);";
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        var refused = await RefusedAsync(profile);
        Assert.Equal(RemoteErrorKind.HostKeyChanged, refused.Kind);
        Assert.True((await _host.Connections.GetTrustedHostsAsync(default)).Single().IsDamaged);
    }

    [Fact]
    public async Task A_trusted_host_entry_cannot_be_moved_to_another_server()
    {
        await _host.ConnectedProfileAsync();
        await using (var connection = await _host.Get<SqliteDatabase>().OpenAsync(default))
        {
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE trusted_hosts SET host = 'other.example';";
            await command.ExecuteNonQueryAsync();
        }

        Assert.True((await _host.Get<ITrustedHostStore>().FindAsync("other.example", _host.Server.Port, default))!.IsDamaged);
    }

    [Theory]
    [InlineData(TestSftpServer.User, "wrong")]
    [InlineData("somebody", TestSftpServer.Password)]
    public async Task Wrong_credentials_are_reported_as_such(string user, string password)
    {
        var profile = _host.Profile(p => p with { UserName = user });
        await _host.TrustAsync(profile);

        var refused = await RefusedAsync(profile, password);

        Assert.Equal(RemoteErrorKind.AuthenticationFailed, refused.Kind);
        Assert.False(refused.IsTemporary);
        Assert.DoesNotContain(password, refused.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a passphrase")]
    public async Task A_private_key_logs_in_with_and_without_a_passphrase(string? passphrase)
    {
        var profile = await KeyProfileAsync(passphrase);

        await using var files = await _host.Connections.ConnectAsync(profile, passphrase, default);

        Assert.True(files.IsConnected);
    }

    [Fact]
    public async Task Problems_with_a_private_key_say_what_is_wrong()
    {
        var profile = await KeyProfileAsync("a passphrase");

        Assert.Equal(RemoteErrorKind.SecretMissing, (await RefusedAsync(profile, null)).Kind);
        var wrong = await RefusedAsync(profile, "not the passphrase");
        Assert.Equal(RemoteErrorKind.PassphraseWrong, wrong.Kind);
        Assert.DoesNotContain("not the passphrase", wrong.ToString());
        Assert.Equal(RemoteErrorKind.KeyFileUnusable, (await RefusedAsync(profile with { PrivateKeyPath = @"C:\does\not\exist" }, null)).Kind);
        Assert.Equal(RemoteErrorKind.KeyFileUnusable, (await RefusedAsync(profile with { PrivateKeyPath = _host.Data.File("text", "hello") }, null)).Kind);
        _host.Server.AllowedKeys.Clear();
        Assert.Equal(RemoteErrorKind.AuthenticationFailed, (await RefusedAsync(profile, "a passphrase")).Kind);
    }

    private async Task<RemoteConnectionProfile> KeyProfileAsync(string? passphrase)
    {
        var key = SshAlgorithms.PublicKey.ECDsaSha2Nistp384.GenerateKeyPair();
        _host.Server.AllowedKeys.Add(key);
        var file = _host.Data.File("id_" + Guid.NewGuid().ToString("N"), KeyPair.ExportPrivateKey(key, passphrase, KeyFormat.OpenSsh, KeyEncoding.Pem));
        var profile = _host.Profile(p => p with { Authentication = RemoteAuthentication.PrivateKey, PrivateKeyPath = file });
        await _host.TrustAsync(profile with { Authentication = RemoteAuthentication.Password });
        return profile;
    }

    [Fact]
    public async Task Servers_that_cannot_be_reached_are_told_apart()
    {
        var port = TestSftpServer.FreePort();
        Assert.Equal(RemoteErrorKind.Unreachable, (await RefusedAsync(_host.Profile(p => p with { Port = port }))).Kind);
        Assert.Equal(RemoteErrorKind.HostNotFound, (await RefusedAsync(_host.Profile(p => p with { Host = "does-not-exist.invalid" }))).Kind);

        // Something that accepts the connection and then says nothing.
        using var mute = new TcpListener(IPAddress.Loopback, 0);
        mute.Start();
        var silent = await RefusedAsync(_host.Profile(p => p with { Port = ((IPEndPoint)mute.LocalEndpoint).Port, ConnectTimeout = TimeSpan.FromSeconds(1) }));
        Assert.Equal(RemoteErrorKind.Timeout, silent.Kind);
        Assert.True(silent.IsTemporary);
    }

    [Fact]
    public async Task Connecting_can_be_cancelled()
    {
        using var mute = new TcpListener(IPAddress.Loopback, 0);
        mute.Start();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _host.Connections.ConnectAsync(
            _host.Profile(p => p with { Port = ((IPEndPoint)mute.LocalEndpoint).Port, ConnectTimeout = TimeSpan.FromSeconds(30) }), "x", cancel.Token));
    }

    [Fact]
    public async Task Secrets_are_stored_protected_and_appear_nowhere_else()
    {
        var profile = await _host.ConnectedProfileAsync();
        await using (await _host.Connections.ConnectAsync(profile.Id, default))
        {
        }

        await RefusedAsync(profile, "another secret");
        SqliteConnection.ClearAllPools();

        Assert.DoesNotContain(TestSftpServer.Password, _host.Log.Text);
        Assert.DoesNotContain("another secret", _host.Log.Text);
        foreach (var file in Directory.EnumerateFiles(_host.DataDirectory, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(TestSftpServer.Password, System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(file)));
        }

        Assert.DoesNotContain(TestSftpServer.Password, profile.ToString());
    }

    [Fact]
    public async Task A_secret_that_should_not_be_kept_lives_only_in_memory()
    {
        var connections = _host.Connections;
        var profile = await connections.SaveAsync(_host.Profile(), TestSftpServer.Password, keepSecret: false, default);
        await _host.TrustAsync(profile);
        Assert.Null(profile.SecretReference);
        await using (await connections.ConnectAsync(profile.Id, default))
        {
        }

        // A new start of the application: same data, but nothing in memory.
        var later = new RemoteConnections(_host.Get<IRemoteProfileStore>(), _host.Get<ISecretStore>(), _host.Get<ITrustedHostStore>(), _host.Get<IRemoteGateway>(), TimeProvider.System);
        Assert.Equal(RemoteErrorKind.SecretMissing, (await Assert.ThrowsAsync<RemoteException>(() => later.ConnectAsync(profile.Id, default))).Kind);

        // Changing one's mind keeps the secret that is known, and forgetting it deletes the stored one.
        profile = await connections.SaveAsync(profile, null, keepSecret: true, default);
        Assert.Equal(TestSftpServer.Password, await _host.Get<ISecretStore>().GetAsync(profile.SecretReference!, default));
        var reference = profile.SecretReference!;
        profile = await connections.SaveAsync(profile, null, keepSecret: false, default);
        Assert.Null(profile.SecretReference);
        Assert.Null(await _host.Get<ISecretStore>().GetAsync(reference, default));
        await using var files = await connections.ConnectAsync(profile.Id, default);
        Assert.True(files.IsConnected);
    }

    [Fact]
    public async Task Profiles_can_be_edited_duplicated_and_deleted()
    {
        var profile = await _host.ConnectedProfileAsync();
        var renamed = await _host.Connections.SaveAsync(profile with { Name = "renamed" }, null, keepSecret: true, default);
        Assert.Equal(profile.SecretReference, renamed.SecretReference);

        var copy = await _host.Connections.DuplicateAsync(renamed, "copy", default);
        Assert.Null(copy.SecretReference);
        Assert.Equal(["copy", "renamed"], (await _host.Connections.GetProfilesAsync(default)).Select(p => p.Name));

        var store = _host.Get<IRemoteProfileStore>();
        await store.AddRecentAsync(renamed.Id, "/var/log", default);
        await store.SetFavouriteAsync(renamed.Id, "/srv", true, default);
        await store.AddRecentAsync(renamed.Id, "/srv", default);
        Assert.Equal([("/srv", true), ("/var/log", false)], (await store.GetLocationsAsync(renamed.Id, default)).Select(l => (l.Path, l.IsFavourite)));

        await _host.Connections.DeleteAsync(renamed, default);
        Assert.Equal(["copy"], (await _host.Connections.GetProfilesAsync(default)).Select(p => p.Name));
        Assert.Empty(await store.GetLocationsAsync(renamed.Id, default));
        Assert.Null(await _host.Get<ISecretStore>().GetAsync(renamed.SecretReference!, default));
    }

    [Fact]
    public async Task One_connection_serves_everything_that_uses_a_profile()
    {
        var profile = await _host.ConnectedProfileAsync();
        var pool = _host.Get<RemoteSessionPool>();
        var logins = _host.Server.Logins;

        var leases = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => pool.AcquireAsync(profile.Id, default)));
        Assert.Equal(logins + 1, _host.Server.Logins);
        Assert.Single(leases.Select(l => l.Files).Distinct());
        foreach (var lease in leases)
        {
            await lease.DisposeAsync();
        }

        await using (await pool.AcquireAsync(profile.Id, default))
        {
            Assert.Equal(logins + 1, _host.Server.Logins);
        }

        // A changed profile must not go on using the connection that was made with the old one.
        await _host.Connections.SaveAsync(profile, null, true, default);
        await using var next = await pool.AcquireAsync(profile.Id, default);
        Assert.Equal(logins + 2, _host.Server.Logins);
    }

    [Fact]
    public async Task A_number_of_simultaneous_operations_is_not_exceeded()
    {
        var profile = await _host.ConnectedProfileAsync();
        await using var lease = await _host.Get<RemoteSessionPool>().AcquireAsync(profile.Id, default);
        var (running, most) = (0, 0);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => lease.RunAsync(async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            await Task.Delay(20);
            return Interlocked.Decrement(ref running);
        }, default)));

        Assert.Equal(RemoteSessionPool.OperationsPerConnection, most);

        static void InterlockedMax(ref int target, int value)
        {
            for (var seen = target; value > seen && Interlocked.CompareExchange(ref target, value, seen) is var was && was != seen; seen = was)
            {
            }
        }
    }
}
