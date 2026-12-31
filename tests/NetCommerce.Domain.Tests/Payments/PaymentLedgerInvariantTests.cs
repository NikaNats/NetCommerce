#pragma warning disable CA5394 // Random is not used for security here

using NetCommerce.Domain.Shared;
using NetCommerce.Payments.Domain.Transactions;

namespace NetCommerce.Domain.Tests.Payments;

/// <summary>
///     The ledger of one payment through random partial refunds that succeed, fail, or are first
///     confirmed and then sent back by the card network.
/// </summary>
public class PaymentLedgerInvariantTests
{
    private const decimal Paid = 100m;

    [Theory]
    [MemberData(nameof(Seeds))]
    public void LedgerAlwaysKnowsWhatIsLeft_AndNeverPromisesMore(int seed)
    {
        var random = new Random(seed);
        var payment = PaymentTransaction.Create(
            Guid.NewGuid(), Money.Create(Paid, "GEL"), PaymentProvider.Stripe, "key");
        payment.MarkAsCompleted("pi_1");

        for (var step = 0; step < 200; step++)
        {
            var amount = random.Next(1, 6000) / 100m;
            var left = payment.RefundableAmount.Amount;

            if (random.Next(2) == 0)
            {
                var accepted = TryStart(payment, amount);
                accepted.ShouldBe(amount <= left, $"step {step}: {amount} of {left}");
            }
            else if (payment.Refunds.Where(r => r.Status != PaymentRefundStatus.Failed).ToList() is { Count: > 0 } open)
            {
                var refund = open[random.Next(open.Count)];
                if (random.Next(2) == 0)
                    payment.CompleteRefund(refund);
                else
                    payment.FailRefund(refund, "Card closed");
            }

            var claimed = Sum(payment, r => r.Status != PaymentRefundStatus.Failed);
            var settled = Sum(payment, r => r.Status == PaymentRefundStatus.Succeeded);

            claimed.ShouldBeLessThanOrEqualTo(Paid, $"step {step}");
            payment.RefundedAmount.ShouldBe(settled, $"step {step}");
            payment.RefundableAmount.Amount.ShouldBe(Paid - claimed, $"step {step}");
            payment.Status.ShouldBe(settled == Paid ? PaymentStatus.Refunded : PaymentStatus.Completed, $"step {step}");
        }
    }

    [Theory]
    [InlineData(PaymentStatus.Pending)]
    [InlineData(PaymentStatus.Failed)]
    [InlineData(PaymentStatus.OutcomeUnknown)]
    public void MoneyThatWasNotTaken_CannotBeReturned(PaymentStatus status)
    {
        var payment = PaymentTransaction.Create(
            Guid.NewGuid(), Money.Create(Paid, "GEL"), PaymentProvider.Stripe, "key");
        if (status == PaymentStatus.Failed)
            payment.MarkAsFailed("Declined");
        if (status == PaymentStatus.OutcomeUnknown)
            payment.MarkOutcomeUnknown("No answer");

        payment.Status.ShouldBe(status);
        payment.RefundableAmount.Amount.ShouldBe(0m);
        TryStart(payment, 1m).ShouldBeFalse();
    }

    [Fact]
    public void RefundInAnotherCurrency_IsRefused()
    {
        var payment = PaymentTransaction.Create(
            Guid.NewGuid(), Money.Create(Paid, "GEL"), PaymentProvider.Stripe, "key");
        payment.MarkAsCompleted("pi_1");

        Should.Throw<InvalidOperationException>(
            () => payment.StartRefund(Guid.NewGuid(), Money.Create(10m, "USD"), "Damaged"));
        payment.Refunds.ShouldBeEmpty();
    }

    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, 25)];

    private static decimal Sum(PaymentTransaction payment, Func<PaymentRefund, bool> which) =>
        payment.Refunds.Where(which).Sum(r => r.Amount);

    private static bool TryStart(PaymentTransaction payment, decimal amount)
    {
        try
        {
            payment.StartRefund(Guid.NewGuid(), Money.Create(amount, "GEL"), "Damaged");
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
