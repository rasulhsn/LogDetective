using LogDetective.Domain.Errors;
using LogDetective.Domain.Logs;

namespace LogDetective.Domain.Tests;

public class ErrorFingerprinterTests
{
    private static LogEntry Error(string message, string? type = "System.InvalidOperationException", string? stack = null) => new()
    {
        RecordId = Guid.NewGuid().ToString(),
        SourceId = "s",
        Body = message,
        SeverityNumber = 17,
        ExceptionType = type,
        ExceptionMessage = message,
        StackTrace = stack,
    };

    [Fact]
    public void Variable_values_do_not_split_groups()
    {
        var fp = new ErrorFingerprinter();
        var a = fp.Compute(Error("Order 12345 not found for customer 3f2504e0-4f89-11d3-9a0c-0305e82c3301 at 2026-12-04T10:00:00Z"));
        var b = fp.Compute(Error("Order 99 not found for customer 7c9e6679-7425-40de-944b-e07fc1f90ae7 at 2026-12-05T11:22:33Z"));

        Assert.Equal(a.Fingerprint, b.Fingerprint);
    }

    [Fact]
    public void Different_exception_types_produce_different_fingerprints()
    {
        var fp = new ErrorFingerprinter();
        var a = fp.Compute(Error("Something failed", "System.TimeoutException"));
        var b = fp.Compute(Error("Something failed", "System.IO.IOException"));

        Assert.NotEqual(a.Fingerprint, b.Fingerprint);
    }

    [Fact]
    public void Fingerprint_is_deterministic_across_instances()
    {
        var entry = Error("Payment 42 declined", stack: "   at Pay.Service.Charge() in C:\\src\\Pay.cs:line 10\n   at Pay.Api.Post()");
        Assert.Equal(new ErrorFingerprinter().Compute(entry).Fingerprint, new ErrorFingerprinter().Compute(entry).Fingerprint);
    }

    [Fact]
    public void Line_numbers_are_ignored_by_default_but_can_be_kept()
    {
        var e1 = Error("x", stack: @"   at A.B() in C:\a.cs:line 10");
        var e2 = Error("x", stack: @"   at A.B() in C:\a.cs:line 99");

        Assert.Equal(new ErrorFingerprinter().Compute(e1).Fingerprint, new ErrorFingerprinter().Compute(e2).Fingerprint);

        var strict = new ErrorFingerprinter(new FingerprintOptions { IgnoreLineNumbers = false });
        // With line numbers kept, the same frame at different lines is a different error.
        Assert.NotEqual(strict.Compute(e1).Fingerprint, strict.Compute(e2).Fingerprint);
    }

    [Fact]
    public void Number_normalization_can_be_disabled()
    {
        var options = new FingerprintOptions { NormalizeNumbers = false };
        var fp = new ErrorFingerprinter(options);
        Assert.NotEqual(fp.Compute(Error("code 1")).Fingerprint, fp.Compute(Error("code 2")).Fingerprint);
    }

    [Fact]
    public void Error_candidates_are_errors_or_records_with_exceptions()
    {
        Assert.True(ErrorFingerprinter.IsErrorCandidate(Error("x")));
        Assert.True(ErrorFingerprinter.IsErrorCandidate(new LogEntry { RecordId = "1", SourceId = "s", Body = "w", SeverityNumber = 13, ExceptionType = "X.YException" }));
        Assert.False(ErrorFingerprinter.IsErrorCandidate(new LogEntry { RecordId = "1", SourceId = "s", Body = "i", SeverityNumber = 9 }));
    }
}
