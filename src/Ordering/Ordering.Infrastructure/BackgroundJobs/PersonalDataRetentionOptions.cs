using System.ComponentModel.DataAnnotations;

namespace NetCommerce.Ordering.Infrastructure.BackgroundJobs;

/// <summary>How long orders keep the customer's personal data, bound from <c>Ordering:Retention</c>.</summary>
public sealed class PersonalDataRetentionOptions
{
    public const string SectionName = "Ordering:Retention";

    /// <summary>
    ///     Full calendar years after the year in which the order closed. Tax documents must be kept
    ///     for three (Tax Code of Georgia, article 72), so a shorter period is refused. The privacy
    ///     page shows this number.
    /// </summary>
    [Range(3, 10, ErrorMessage = "Ordering:Retention:Years must be between 3 and 10.")]
    public int Years { get; set; } = 3;

    /// <summary>Orders closed before this moment have outlived the period.</summary>
    public DateTime CutoffAt(DateTime utcNow) =>
        new(utcNow.Year - Years, 1, 1, 0, 0, 0, DateTimeKind.Utc);
}
