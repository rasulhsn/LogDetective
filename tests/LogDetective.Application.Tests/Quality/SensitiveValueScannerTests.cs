using System.Diagnostics;
using LogDetective.Application.Masking;

namespace LogDetective.Application.Tests.Quality;

public class SensitiveValueScannerTests
{
    // Assembled at run time, so that tools which search source code for secrets do not take test data for one.
    private const string Jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9" + ".eyJzdWIiOiIxMjM0NTY3ODkwIn0" + ".dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";
    private const string AwsKey = "AKIA" + "IOSFODNN7ABCDEFG";
    private const string PemHeader = "-----BEGIN RSA " + "PRIVATE KEY-----";
    private const string PemFooter = "-----END RSA " + "PRIVATE KEY-----";

    [Theory]
    [InlineData("login password=Winter2026!", "password", "Winter2026!")]
    [InlineData("""{"dbPassword":"s3cr3t value","user":"a"}""", "password", "s3cr3t value")]
    [InlineData("""{"message":"{\"password\":\"abc123\"}"}""", "password", "abc123")]
    [InlineData("x-api-key: 9f8e7d6c5b4a39281706", "api-key", "9f8e7d6c5b4a39281706")]
    [InlineData("using key " + AwsKey + " now", "api-key", AwsKey)]
    [InlineData("access_token=abcdef123456", "access-token", "abcdef123456")]
    [InlineData("""{"refreshToken":"r-0011223344"}""", "refresh-token", "r-0011223344")]
    [InlineData("Authorization: Bearer abc.def-1234567", "authorization", "Bearer abc.def-1234567")]
    [InlineData("header was Basic dXNlcjpwYXNz here", "authorization", "Basic dXNlcjpwYXNz")]
    [InlineData("got " + Jwt + " back", "jwt", Jwt)]
    [InlineData("Server=db1;Database=shop;User Id=sa;Password=Pa55word;Encrypt=true", "connection-string", "Pa55word")]
    [InlineData("connecting to postgres://app:Pa55word@db1:5432/shop", "connection-string", "Pa55word")]
    [InlineData("Cookie: ASP.NET_SessionId=ab12cd34ef56", "session", "ASP.NET_SessionId=ab12cd34ef56")]
    [InlineData("sessionId=ab12cd34ef56", "session", "ab12cd34ef56")]
    [InlineData("GET /files/a.txt?sig=0a1b2c3d4e5f&x=1", "url-parameter", "0a1b2c3d4e5f")]
    [InlineData("GET /login?user=a&password=abc123", "url-parameter", "abc123")]
    [InlineData("mail to anna.smith@contoso.com sent", "email", "anna.smith@contoso.com")]
    [InlineData("called +49 (170) 123-4567", "phone", "+49 (170) 123-4567")]
    [InlineData("""{"phone":"0170 1234567"}""", "phone", "0170 1234567")]
    [InlineData("card 4111 1111 1111 1111 accepted", "card", "4111 1111 1111 1111")]
    [InlineData("card=5555555555554444", "card", "5555555555554444")]
    [InlineData("paid from DE89370400440532013000", "personal-id", "DE89370400440532013000")]
    [InlineData("""{"dateOfBirth":"1990-02-01"}""", "personal-id", "1990-02-01")]
    public void Confidential_value_is_found_and_hidden(string text, string kind, string value)
    {
        var match = Assert.Single(SensitiveValueScanner.Default.Scan(text));

        Assert.Equal(kind, match.Kind.Id);
        Assert.Equal(value, text.Substring(match.Start, match.Length));
        Assert.DoesNotContain(value, SensitiveValueScanner.Default.Hide(text));
    }

    [Theory]
    [InlineData("password: incorrect")]
    [InlineData("Password reset requested for user 42")]
    [InlineData("password=***")]
    [InlineData("password={Password}")]
    [InlineData("password=xxxxxxxx")]
    [InlineData("passwordLength=12 passwordHashRounds=10")]
    [InlineData("token: expired")]
    [InlineData("tokenCount=5120000 cancellationTokenSource=2")]
    [InlineData("Basic authentication failed")]
    [InlineData("eyJabc is not a token")]
    [InlineData("Server=db1;Database=shop;Integrated Security=true")]
    [InlineData("redis://cache:6379/0")]
    [InlineData("mail to someone@example.com")]
    [InlineData("loaded icon@2x.png")]
    [InlineData("2026-12-04T10:00:00.123+02:00 started")]
    [InlineData("order 4111111111111112 created")]
    [InlineData("order 1234567812345670 created")]
    [InlineData("time 1796378400000000000")]
    [InlineData("id 4111111111111111abc")]
    [InlineData("trace 4bf92f3577b34da6a3ce929d0e0e4736")]
    [InlineData("sum 1+4917012345678")]
    [InlineData("GET /files?page=12345678&size=20")]
    [InlineData("")]
    [InlineData(null)]
    public void Harmless_text_is_not_reported(string? text) => Assert.Empty(SensitiveValueScanner.Default.Scan(text));

    [Fact]
    public void Private_key_is_hidden_as_a_whole()
    {
        var text = $"key {PemHeader}\nMIIEow\nIBAAKC\n{PemFooter} end";

        Assert.Equal("key *** end", SensitiveValueScanner.Default.Hide(text));
        Assert.Equal("key ***", SensitiveValueScanner.Default.Hide($"key {PemHeader}\nMIIEow cut off"));
    }

    [Fact]
    public void Value_that_fits_two_kinds_is_counted_once()
    {
        Assert.Equal(SensitiveKinds.Authorization, Assert.Single(SensitiveValueScanner.Default.Scan($"Authorization: Bearer {Jwt}")).Kind);
        Assert.Equal(SensitiveKinds.AccessToken, Assert.Single(SensitiveValueScanner.Default.Scan($"access_token={Jwt}")).Kind);
    }

    [Fact]
    public void Own_fields_patterns_and_exclusions_are_used()
    {
        var scanner = new SensitiveValueScanner(new SensitiveScanOptions
        {
            SecretFields = ["loyalty_pin"], PersonalFields = ["member"], UncheckedFields = ["sampleToken"], AllowedValues = ["^test-"],
            Patterns = [("Contract", @"\bCT-(?<value>\d{6})\b", true)],
        });

        Assert.Equal(SensitiveKinds.CustomSecret, Assert.Single(scanner.Scan("loyaltyPin=4711")).Kind);
        Assert.Equal(SensitiveKinds.PersonalId, Assert.Single(scanner.Scan("""{"member":"Anna"}""")).Kind);
        Assert.Equal("contract CT-*** ok", scanner.Hide("contract CT-123456 ok"));
        Assert.Empty(scanner.Scan("sample_token=abcdef123456"));
        Assert.Empty(scanner.Scan("password=test-1234"));
        Assert.ThrowsAny<ArgumentException>(() => new SensitiveValueScanner(new SensitiveScanOptions { AllowedValues = ["("] }));
    }

    [Fact]
    public void Time_grows_with_the_length_only()
    {
        string[] hostile =
        [
            string.Concat(Enumerable.Repeat("password=", 100_000)), new('=', 500_000), new('1', 500_000), string.Concat(Enumerable.Repeat("a@", 300_000)),
            string.Concat(Enumerable.Repeat("Bearer ", 100_000)), string.Concat(Enumerable.Repeat("1 ", 300_000)), string.Concat(Enumerable.Repeat("\"", 500_000)) + "=",
        ];

        var watch = Stopwatch.StartNew();
        Assert.All(hostile, h => SensitiveValueScanner.Default.Scan(h));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Fact]
    public void Masker_hides_the_new_kinds_and_can_be_forced_on()
    {
        var masker = new SensitiveDataMasker();
        Assert.Equal("sessionId=ab12cd34ef56", masker.Apply("sessionId=ab12cd34ef56"));

        var forced = masker.AlwaysOn();
        Assert.DoesNotContain("ab12cd34ef56", forced.Apply("sessionId=ab12cd34ef56"));
        Assert.Equal(SensitiveDataMasker.Mask, forced.ApplyToValue("ab12cd34ef56", "session_id"));
        Assert.Equal(SensitiveDataMasker.Mask, forced.ApplyToValue(19900201L, "ssn"));
        Assert.Equal("abc", forced.ApplyToValue("abc", "city"));
        Assert.False(masker.IsEnabled);
    }
}
