#nullable enable
using System.Reflection;
using NetCommerce.Kernel.Application;
using Shouldly;
using Wolverine.Attributes;
using Wolverine.Persistence;
using Xunit;

namespace NetCommerce.Architecture.Tests;

/// <summary>
///     Handlers run in a database transaction by default. These are the two kinds that must not:
///     queries, which would pay for a transaction they do not need, and calls to a payment
///     provider, which would hold a connection for as long as the provider takes to answer.
/// </summary>
public sealed class HandlerTransactionTests
{
    private static readonly MethodInfo[] HandlerMethods =
    [
        .. new[]
            {
                "Catalog.Infrastructure", "Ordering.Infrastructure", "Inventory.Infrastructure",
                "Payments.Application", "Payments.Infrastructure", "Finance.Infrastructure",
                "Shipping.Application"
            }
            .SelectMany(name => Assembly.Load(name).GetTypes())
            .Where(type => type.GetCustomAttribute<WolverineHandlerAttribute>() is not null
                           || type.Name.EndsWith("Handler", StringComparison.Ordinal))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance))
            .Where(method => method.Name is "Handle" or "HandleAsync" && method.GetParameters().Length > 0)
    ];

    [Fact]
    public void QueryHandlers_ShouldNotOpenATransaction()
    {
        var queries = HandlerMethods.Where(IsQuery).ToList();

        queries.ShouldNotBeEmpty();
        queries.Where(method => !Has<NonTransactionalAttribute>(method, _ => true)).Select(Name)
            .ShouldBeEmpty("mark the handler [NonTransactional]");
    }

    [Fact]
    public void HandlersThatCallAPaymentProvider_ShouldNotHoldATransactionDuringTheCall()
    {
        var providerCalls = HandlerMethods.Where(CallsPaymentProvider).ToList();

        providerCalls.ShouldNotBeEmpty();
        providerCalls
            .Where(method => !Has<TransactionalAttribute>(method, a => a.Mode == TransactionMiddlewareMode.Lightweight))
            .Select(Name)
            .ShouldBeEmpty("mark the handler [Transactional(Mode = TransactionMiddlewareMode.Lightweight)]");
    }

    private static bool IsQuery(MethodInfo method) =>
        method.GetParameters()[0].ParameterType.GetInterfaces()
            .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQuery<>));

    private static bool CallsPaymentProvider(MethodInfo method) =>
        method.GetParameters()
            .Concat(method.DeclaringType!.GetConstructors().SelectMany(c => c.GetParameters()))
            .Any(parameter => parameter.ParameterType.Name is "IPaymentGateway" or "IPaymentGateways");

    private static bool Has<TAttribute>(MethodInfo method, Func<TAttribute, bool> matches) where TAttribute : Attribute =>
        method.GetCustomAttributes<TAttribute>()
            .Concat(method.DeclaringType!.GetCustomAttributes<TAttribute>())
            .Any(matches);

    private static string Name(MethodInfo method) =>
        $"{method.DeclaringType!.Name}.{method.Name}({method.GetParameters()[0].ParameterType.Name})";
}
