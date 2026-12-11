using CleanArchCqrs.Application.Common.Utils;
using Xunit;

namespace CleanArchCqrs.Tests.Utils;

public class DisplayTimeTests
{
    [Fact]
    public void FormatDate_ConvertsUtcToVietnamTime_CrossesMidnightCorrectly()
    {
        // 18:00 UTC on Nov 29 is 01:00 on Nov 30 in Vietnam (+07:00)
        var utcTime = new DateTimeOffset(2026, 11, 29, 18, 0, 0, TimeSpan.Zero);

        var result = DisplayTime.FormatDate(utcTime);

        Assert.Equal("30/11/2026", result);
    }

    [Fact]
    public void FormatDateTime_FormatsWithVietnamTimeAndSuffix()
    {
        var utcTime = new DateTimeOffset(2026, 11, 29, 18, 30, 0, TimeSpan.Zero);

        var result = DisplayTime.FormatDateTime(utcTime);

        Assert.Equal("30/11/2026 01:30 (giờ VN)", result);
    }
}
