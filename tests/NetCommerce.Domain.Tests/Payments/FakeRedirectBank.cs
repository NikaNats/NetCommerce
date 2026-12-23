using NetCommerce.Domain.Shared;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Payments.Application.Gateways;
using NetCommerce.Payments.Domain.Transactions;

namespace NetCommerce.Domain.Tests.Payments;

/// <summary>
///     A bank in the manner of BOG and TBC: it opens a payment, sends the buyer to its own page and
///     reports the result later. Proves that the payment module does not depend on how Stripe works.
/// </summary>
internal sealed class FakeRedirectBank : IPaymentGateway
{
    private sealed record Payment(string Id, PaymentRequest Request)
    {
        public PaymentResultStatus Status { get; set; } = PaymentResultStatus.RequiresAction;
        public List<(string Key, decimal Amount)> Refunds { get; } = [];
    }

    private readonly List<Payment> _payments = [];

    public bool IsDown { get; set; }
    public bool LosesNextAnswer { get; set; }

    public decimal Taken => _payments
        .Where(p => p.Status == PaymentResultStatus.Succeeded).Sum(p => p.Request.Amount.Amount);

    public decimal Refunded => _payments.Sum(p => p.Refunds.Sum(r => r.Amount));

    public PaymentProvider Provider => PaymentProvider.BankOfGeorgia;

    /// <summary>The buyer enters a card on the bank's page. A closed payment takes no card.</summary>
    public void BuyerPays(bool declined = false)
    {
        foreach (var payment in _payments.Where(p => p.Status == PaymentResultStatus.RequiresAction))
        {
            payment.Status = declined ? PaymentResultStatus.Failed
                : payment.Request.AuthorizeOnly ? PaymentResultStatus.Authorized
                : PaymentResultStatus.Succeeded;
        }
    }

    public Task<Result<PaymentResult>> ProcessPaymentAsync(
        PaymentRequest request, CancellationToken cancellationToken = default) => Answer("Payment", () =>
    {
        var payment = _payments.Find(p => p.Request.IdempotencyKey == request.IdempotencyKey);
        if (payment is null)
            _payments.Add(payment = new Payment($"bank-{_payments.Count + 1}", request));
        return ToResult(payment);
    });

    public Task<Result<PaymentResult>> CapturePaymentAsync(
        string externalTransactionId, Money amount, string idempotencyKey, CancellationToken cancellationToken = default) =>
        Answer("Payment", () => Move(externalTransactionId, PaymentResultStatus.Authorized, PaymentResultStatus.Succeeded));

    public Task<Result<PaymentResult>> VoidPaymentAsync(
        string externalTransactionId, CancellationToken cancellationToken = default) =>
        Answer("Payment", () =>
        {
            Move(externalTransactionId, PaymentResultStatus.RequiresAction, PaymentResultStatus.Failed);
            return Move(externalTransactionId, PaymentResultStatus.Authorized, PaymentResultStatus.Failed);
        });

    public Task<Result<PaymentResult>> GetPaymentStatusAsync(
        string externalTransactionId, CancellationToken cancellationToken = default) =>
        Answer("Payment", () => ToResult(Find(externalTransactionId)));

    public Task<Result<PaymentResult?>> FindPaymentAsync(
        Guid orderId, DateTime startedAt, CancellationToken cancellationToken = default) =>
        Answer("Payment", () => _payments.Find(p => p.Request.OrderId == orderId) is { } payment ? ToResult(payment) : null);

    public Task<Result<RefundResult>> ProcessRefundAsync(
        RefundRequest request, CancellationToken cancellationToken = default) => Answer("Refund", () =>
    {
        var payment = Find(request.OriginalTransactionId);
        if (payment.Refunds.Any(r => r.Key == request.IdempotencyKey))
            return new RefundResult(request.IdempotencyKey!, true);
        if (payment.Refunds.Sum(r => r.Amount) + request.Amount.Amount > payment.Request.Amount.Amount)
            return new RefundResult(string.Empty, false, "More than was paid");

        payment.Refunds.Add((request.IdempotencyKey!, request.Amount.Amount));
        return new RefundResult(request.IdempotencyKey!, true);
    });

    public Task<Result<RefundResult?>> FindRefundAsync(
        string externalTransactionId, string idempotencyKey, CancellationToken cancellationToken = default) =>
        Answer("Refund", () => Find(externalTransactionId).Refunds.Any(r => r.Key == idempotencyKey)
            ? new RefundResult(idempotencyKey, true)
            : null);

    private Task<Result<T>> Answer<T>(string area, Func<T> work)
    {
        if (IsDown)
            return Task.FromResult(Result.Failure<T>(Error.Failure($"{area}.NoAnswer", "Connection refused")));

        var answer = work();
        if (!LosesNextAnswer)
            return Task.FromResult(Result.Success(answer));

        LosesNextAnswer = false;
        return Task.FromResult(Result.Failure<T>(Error.Failure($"{area}.NoAnswer", "Connection dropped")));
    }

    private PaymentResult Move(string id, PaymentResultStatus from, PaymentResultStatus to)
    {
        var payment = Find(id);
        if (payment.Status == from)
            payment.Status = to;
        return ToResult(payment);
    }

    private Payment Find(string id) => _payments.Single(p => p.Id == id);

    private static PaymentResult ToResult(Payment payment) => new(
        payment.Id,
        payment.Status,
        payment.Status == PaymentResultStatus.Failed ? "Declined by the bank" : null,
        Amount: payment.Status is PaymentResultStatus.Succeeded or PaymentResultStatus.Authorized
            ? payment.Request.Amount
            : null,
        RedirectUrl: payment.Status == PaymentResultStatus.RequiresAction ? $"https://bank.example/pay/{payment.Id}" : null);
}
