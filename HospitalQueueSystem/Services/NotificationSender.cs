namespace HospitalQueueSystem.Services;

/// <summary>
/// Abstraction for outbound SMS/Email delivery (e.g. AfroMessage, EthioTelecom SMS, SMTP).
/// Replace LoggingNotificationSender with your production gateway client.
/// </summary>
public interface INotificationSender
{
    Task SendSmsAsync(string phoneNumber, string message, CancellationToken ct = default);
    Task SendEmailAsync(string email, string subject, string body, CancellationToken ct = default);
}

public class LoggingNotificationSender : INotificationSender
{
    private readonly ILogger<LoggingNotificationSender> _logger;

    public LoggingNotificationSender(ILogger<LoggingNotificationSender> logger) => _logger = logger;

    public Task SendSmsAsync(string phoneNumber, string message, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(phoneNumber))
            _logger.LogInformation("[SMS-OUTBOX] To={Phone} | {Message}", phoneNumber, message);
        return Task.CompletedTask;
    }

    public Task SendEmailAsync(string email, string subject, string body, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(email))
            _logger.LogInformation("[EMAIL-OUTBOX] To={Email} | Subject={Subject} | {Body}", email, subject, body);
        return Task.CompletedTask;
    }
}
