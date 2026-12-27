using LogDetective.Domain.Logs;

namespace LogDetective.Domain.Tests;

public class SeverityMapperTests
{
    [Theory]
    [InlineData("ERROR", LogSeverity.Error)]
    [InlineData("err", LogSeverity.Error)]
    [InlineData("[WRN]", LogSeverity.Warning)]
    [InlineData("Information", LogSeverity.Information)]
    [InlineData("fail", LogSeverity.Error)]
    [InlineData("crit", LogSeverity.Critical)]
    [InlineData("FATAL", LogSeverity.Critical)]
    [InlineData("dbug", LogSeverity.Debug)]
    [InlineData("trce", LogSeverity.Trace)]
    [InlineData("Verbose", LogSeverity.Trace)]
    [InlineData("17", LogSeverity.Error)]
    [InlineData("whatever", LogSeverity.Unknown)]
    [InlineData(null, LogSeverity.Unknown)]
    [InlineData("", LogSeverity.Unknown)]
    public void FromText_maps_known_tokens(string? text, LogSeverity expected) =>
        Assert.Equal(expected, SeverityMapper.FromText(text));

    [Theory]
    [InlineData(1, LogSeverity.Trace)]
    [InlineData(8, LogSeverity.Debug)]
    [InlineData(9, LogSeverity.Information)]
    [InlineData(16, LogSeverity.Warning)]
    [InlineData(17, LogSeverity.Error)]
    [InlineData(24, LogSeverity.Critical)]
    [InlineData(0, LogSeverity.Unknown)]
    public void FromNumber_uses_opentelemetry_ranges(int number, LogSeverity expected) =>
        Assert.Equal(expected, SeverityMapper.FromNumber(number));

    [Fact]
    public void Original_severity_text_is_preserved_on_entry()
    {
        var entry = new LogEntry
        {
            RecordId = "1", SourceId = "s", Body = "x",
            SeverityText = "fail", SeverityNumber = SeverityMapper.NumberFromText("fail"),
        };

        Assert.Equal("fail", entry.SeverityText);
        Assert.Equal(LogSeverity.Error, entry.Severity);
    }
}
