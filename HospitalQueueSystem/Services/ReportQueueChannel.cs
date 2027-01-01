using System.Threading.Channels;

namespace HospitalQueueSystem.Services;

/// <summary>
/// Thread-safe async queue for decoupled background report generation triggered by reportRequested events.
/// </summary>
public class ReportQueueChannel
{
    private readonly Channel<int> _channel = Channel.CreateUnbounded<int>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    public ValueTask EnqueueAsync(int reportId, CancellationToken ct = default)
        => _channel.Writer.WriteAsync(reportId, ct);

    public IAsyncEnumerable<int> ReadAllAsync(CancellationToken ct)
        => _channel.Reader.ReadAllAsync(ct);
}
