namespace NetCommerce.Finance.Application.Services;

/// <summary>
///     Configuration options for financial alerting.
///     Bound from configuration section "Finance:Alerting".
/// </summary>
public sealed class AlertingOptions
{
    public const string SectionName = "Finance:Alerting";

    /// <summary>
    ///     PagerDuty Events API routing key. Set to enable PagerDuty alerts.
    /// </summary>
    public string? PagerDutyRoutingKey { get; set; }

    /// <summary>
    ///     Threshold in currency amount above which discrepancies trigger alerts.
    ///     Default: $100.00
    /// </summary>
    public decimal DiscrepancyAlertThreshold { get; set; } = 100.00m;

    /// <summary>
    ///     Whether to send email alerts in addition to PagerDuty.
    /// </summary>
    public bool SendEmailAlerts { get; set; } = true;

    /// <summary>
    ///     Who gets the alerts by email. No default: an invented address would send payment
    ///     details to a stranger. While it is empty, every alert logs that nobody was told.
    /// </summary>
    public string? FinanceAlertEmail { get; set; }
}
