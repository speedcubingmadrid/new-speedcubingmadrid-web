using Ams.SharedKernel.Logging;
using Ams.SharedKernel.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Ams.SharedKernel.Tests;

public class SensitiveDestructuringPolicyTests
{
    private sealed class ListSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private sealed class Registration
    {
        public string Username { get; set; } = "cubero";

        [Sensitive]
        public string Nif { get; set; } = "12345678Z";

        [Sensitive]
        public DateOnly BirthDate { get; set; } = new(2012, 3, 9);
    }

    private sealed class Plain
    {
        public string Name { get; set; } = "plain";
    }

    private static (ILogger Logger, ListSink Sink) Create()
    {
        var sink = new ListSink();
        var logger = new LoggerConfiguration().Destructure.With<SensitiveDestructuringPolicy>().WriteTo.Sink(sink).CreateLogger();
        return (logger, sink);
    }

    [Fact]
    public void Sensitive_properties_are_masked_and_the_rest_is_kept()
    {
        var (logger, sink) = Create();

        logger.Information("Registering {@Registration}", new Registration());

        var rendered = sink.Events.Single().Properties["Registration"].ToString();
        Assert.Contains("cubero", rendered, StringComparison.Ordinal);
        Assert.Contains(SensitiveDestructuringPolicy.Mask, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("12345678Z", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("2012", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void Types_without_sensitive_properties_use_default_destructuring()
    {
        var (logger, sink) = Create();

        logger.Information("Plain {@Plain}", new Plain());

        Assert.Contains("plain", sink.Events.Single().Properties["Plain"].ToString(), StringComparison.Ordinal);
    }
}
