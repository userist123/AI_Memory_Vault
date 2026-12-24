using Xunit;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Windows.Audit;

namespace LogAnalyzer.Dfir.Tests;

public class ControlSupportSentenceTests
{
    [Theory]
    [InlineData(10, "se încheie la", "la 10 zile după colectare; planificați actualizarea.")]
    [InlineData(-10, "s-a încheiat la", "extensie plătită (ESU), pe care aplicația nu a verificat-o.")]
    [InlineData(400, "primește actualizări de securitate până la", "")]
    public void The_end_of_support_is_said_as_near_past_or_current(int daysBeforeEnd, string has, string ending)
    {
        var end = WindowsLifecycle.Evaluate(26100, "ServerStandard", DateTimeOffset.UtcNow, "Server").EndOfServicing!.Value;
        var collected = new DateTimeOffset(end.AddDays(-daysBeforeEnd).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero);
        var text = ControlEvaluator.SupportText(26100, "ServerStandard", "Server", collected);
        Assert.Contains(has, text);
        Assert.EndsWith(ending, text);
    }
}
