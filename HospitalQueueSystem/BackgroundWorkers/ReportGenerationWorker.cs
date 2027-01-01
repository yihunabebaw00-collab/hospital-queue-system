using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;

namespace HospitalQueueSystem.BackgroundWorkers;

/// <summary>
/// Background worker subscribed to reportRequested events via ReportQueueChannel.
/// Generates reports asynchronously and emits reportGenerated to distribute copies.
/// </summary>
public class ReportGenerationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ReportQueueChannel _channel;
    private readonly ILogger<ReportGenerationWorker> _logger;

    public ReportGenerationWorker(
        IServiceScopeFactory scopeFactory,
        ReportQueueChannel channel,
        ILogger<ReportGenerationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _channel = channel;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var reportId in _channel.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessReportAsync(reportId, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error generating background report {ReportId}", reportId);
            }
        }
    }

    private async Task ProcessReportAsync(int reportId, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var generator = scope.ServiceProvider.GetRequiredService<ReportGenerator>();
        var emitter = scope.ServiceProvider.GetRequiredService<HospitalEventEmitter>();

        var report = await db.SystemReports.FindAsync(new object[] { reportId }, ct);
        if (report == null || report.Status == ReportStatus.Generated)
            return;

        var result = await generator.BuildAsync(report, ct);
        report.ContentCsv = result.ContentCsv;
        report.SummaryText = result.SummaryText;
        report.GeneratedBy = "ReportGenerationWorker";
        report.GeneratedAt = DateTime.UtcNow;

        await emitter.EmitReportGeneratedAsync(new ReportGeneratedNotificationArgs
        {
            Event = new ReportEventArgs
            {
                EventName = "reportGenerated",
                ReportId = report.Id,
                ReportType = report.ReportType,
                TitleEn = report.TitleEn,
                TitleAm = report.TitleAm,
                SummaryText = report.SummaryText,
                DateFrom = report.DateFrom,
                DateTo = report.DateTo,
                TriggeredBy = report.RequestedBy,
                OccurredAt = DateTime.UtcNow
            },
            BuildResult = result
        });

        report.Status = ReportStatus.Generated;
        await db.SaveChangesAsync(ct);
    }
}
