using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Dorbit.Monitoring.Tests;

public class LoggingTests
{
    [Fact]
    public void ConfigFiltersRoutineInformation_WritesDailyFile_AndRemovesExpiredFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"monitoring-logs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var oldFile = Path.Combine(directory, $"monitoring-{DateTime.Now.AddDays(-10):yyyyMMdd}.log");
        File.WriteAllText(oldFile, "expired");
        var capture = new CaptureSink();
        try
        {
            var config = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json")
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Serilog:WriteTo:1:Args:path"] = Path.Combine(directory, "monitoring-.log")
                }).Build();
            using (var log = new LoggerConfiguration().ReadFrom.Configuration(config).WriteTo.Sink(capture).CreateLogger())
            {
                log.ForContext("SourceContext", "Dorbit.Monitoring.NotificationDispatcher").Information("routine-success");
                log.ForContext("SourceContext", "Dorbit.Monitoring.Lifecycle").Information("worker-started");
                log.Warning("warning-marker");
                log.Error("error-marker");
            }
            Assert.Equal(3, capture.Events.Count);
            Assert.DoesNotContain(capture.Events, x => x.RenderMessage() == "routine-success");
            var file = Assert.Single(Directory.GetFiles(directory));
            Assert.StartsWith($"monitoring-{DateTime.Now:yyyyMMdd}", Path.GetFileName(file));
            var contents = File.ReadAllText(file);
            Assert.Contains("worker-started", contents);
            Assert.Contains("warning-marker", contents);
            Assert.Contains("error-marker", contents);
            Assert.DoesNotContain("routine-success", contents);
            Assert.False(File.Exists(oldFile));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class CaptureSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
