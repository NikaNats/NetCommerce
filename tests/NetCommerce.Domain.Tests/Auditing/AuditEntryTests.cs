using NetCommerce.Kernel.Compliance.Audit;

namespace NetCommerce.Domain.Tests.Auditing;

public class AuditEntryTests
{
    /// <summary>
    ///     The entry is saved together with the action it describes, so a value longer than its
    ///     column makes the action fail too: no customer could cancel an order that way.
    /// </summary>
    [Fact]
    public void ValuesFromTheCaller_AreCutToTheirColumns()
    {
        string tooLong = new('x', 2000);

        var entry = AuditEntry.Create("user-1", tooLong, "Ordering.CancelOrder", "order-1", "Ordering", "{}",
            tooLong, tooLong, tooLong);

        entry.UserRole.Length.ShouldBe(AuditEntry.MaxUserRoleLength);
        entry.CorrelationId.Length.ShouldBe(AuditEntry.MaxCorrelationIdLength);
        entry.IpAddress!.Length.ShouldBe(AuditEntry.MaxIpAddressLength);
        entry.UserAgent!.Length.ShouldBe(AuditEntry.MaxUserAgentLength);
    }
}
