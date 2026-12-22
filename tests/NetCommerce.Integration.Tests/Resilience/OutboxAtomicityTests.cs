#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Catalog.Domain.Categories;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Catalog.Infrastructure.Persistence;
using NetCommerce.Domain.Shared;
using NetCommerce.Finance.Infrastructure.Persistence;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Inventory.Infrastructure.Persistence;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Kernel.EfCore;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Payments.Infrastructure.Persistence;
using NetCommerce.Shipping.Infrastructure.Persistence;
using Npgsql;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Resilience;

/// <summary>
///     A module commits its rows and its messages together, in the one place Wolverine
///     recovers messages from after a crash.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
public sealed class OutboxAtomicityTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    public static TheoryData<Type> ModuleContexts =>
    [
        typeof(CatalogDbContext),
        typeof(OrderingDbContext),
        typeof(InventoryDbContext),
        typeof(PaymentsDbContext),
        typeof(FinanceDbContext),
        typeof(ShippingDbContext)
    ];

    [Theory]
    [MemberData(nameof(ModuleContexts))]
    public void ModuleContext_ShouldStoreEnvelopesWhereWolverineRecoversThem(Type contextType)
    {
        var context = (DbContext)Services.GetRequiredService(contextType);

        var envelopeSchemas = context.Model.GetEntityTypes()
            .Where(e => e.GetTableName()?.StartsWith("wolverine_", StringComparison.Ordinal) == true)
            .Select(e => e.GetSchema())
            .ToList();

        envelopeSchemas.ShouldNotBeEmpty();
        envelopeSchemas.ShouldAllBe(schema => schema == NetCommerceDatabase.MessagingSchema);
    }

    [Fact]
    public async Task MigratedDatabase_ShouldHaveEnvelopeTablesOnlyInTheMessagingSchema()
    {
        await using var connection = new NpgsqlConnection(Fixture.PostgresConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT DISTINCT table_schema FROM information_schema.tables WHERE table_name LIKE 'wolverine\\_%'";

        var schemas = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            schemas.Add(reader.GetString(0));

        schemas.ShouldBe([NetCommerceDatabase.MessagingSchema]);
    }

    /// <summary>
    ///     An order without its fulfilment message would never be charged or shipped, and the
    ///     customer would wait forever. If the message cannot be stored, neither may the order.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WhenItsMessageCannotBeStored_ShouldNotSaveTheOrder()
    {
        var command = await CreateCheckoutAsync();

        await ExecuteSqlAsync("""
            ALTER TABLE wolverine.wolverine_incoming_envelopes ADD CONSTRAINT ck_test_reject_start
                CHECK (message_type NOT LIKE '%StartOrderFulfillmentCommand') NOT VALID;
            """);
        try
        {
            await Should.ThrowAsync<Exception>(() => InvokeAsync(command));
        }
        finally
        {
            await ExecuteSqlAsync(
                "ALTER TABLE wolverine.wolverine_incoming_envelopes DROP CONSTRAINT ck_test_reject_start;");
        }

        await using var db = Fixture.CreateOrderingDbContext();
        (await db.Orders.CountAsync(o => o.CustomerId == command.CustomerId)).ShouldBe(0);

        // The customer's second try, with the same idempotency key, goes through.
        (await InvokeAsync(command)).IsSuccess.ShouldBeTrue();
        (await db.Orders.CountAsync(o => o.CustomerId == command.CustomerId)).ShouldBe(1);
    }

    private async Task<Result<Guid>> InvokeAsync(CreateOrderCommand command)
    {
        using var scope = Fixture.Host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<Result<Guid>>(command);
    }

    private async Task<CreateOrderCommand> CreateCheckoutAsync()
    {
        await using var catalog = Fixture.CreateCatalogDbContext();
        var category = Category.Create("Outbox", "Outbox test goods");
        var product = Product.Create("Lamp", "Desk lamp", $"SKU-{Guid.NewGuid():N}", Money.Create(10m, "GEL"), category.Id);
        product.Publish();
        catalog.Categories.Add(category);
        catalog.Products.Add(product);
        await catalog.SaveChangesAsync();

        var address = new AddressDto("5 Rustaveli Ave", "Tbilisi", "TB", "0105", "GE", "Test Customer", "+995500000000");
        return new CreateOrderCommand(
            Guid.NewGuid(), "customer@test.com", "Test Customer", [new OrderItemRequest(product.Id, 1)],
            address, address, "pm_card_visa", Guid.NewGuid().ToString());
    }

    private async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Fixture.PostgresConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Constant statements of this class, never user input
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }
}
