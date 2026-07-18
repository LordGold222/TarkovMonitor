using System.Text;
using Xunit;

namespace TarkovMonitor.Tests;

public class LogMonitorTests
{
    [Fact]
    public void FindRecordStart_FindsRecordAfterMultilineJson()
    {
        var text = new StringBuilder(
            "2026-07-17 10:00:00.000|first\n{\n  \"value\": 1\n}\n" +
            "2026-07-17 10:00:01.000|second");

        var next = LogMonitor.FindRecordStart(text, 1);

        Assert.Equal(text.ToString().IndexOf("2026-07-17 10:00:01.000|", StringComparison.Ordinal), next);
    }

    [Fact]
    public void FindRecordStart_SupportsTimezoneOffset()
    {
        var text = new StringBuilder(
            "prefix\n2026-07-17 10:00:00.000 -04:00|message");

        Assert.Equal(7, LogMonitor.FindRecordStart(text, 0));
    }

    [Fact]
    public void FindRecordStart_DoesNotTreatTimestampInsideMessageAsRecord()
    {
        var text = new StringBuilder(
            "2026-07-17 10:00:00.000|contains 2026-07-17 10:00:01.000| inline");

        Assert.Equal(-1, LogMonitor.FindRecordStart(text, 1));
    }
}
