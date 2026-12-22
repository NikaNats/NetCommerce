#nullable enable
using Microsoft.Extensions.Configuration;
using NetCommerce.Kernel.EfCore;
using Npgsql;
using Shouldly;

namespace NetCommerce.Integration.Tests.Infrastructure;

/// <summary>
///     Startup must stop with a clear message when the database settings are missing or outdated.
///     Pure unit tests, no containers.
/// </summary>
public sealed class NetCommerceDatabaseTests
{
    private const string Database = "Host=db.test;Database=netcommerce;Username=u;Password=p";

    [Fact]
    public void ConnectionString_ShouldGetItsOwnNamedPool()
    {
        var result = new NpgsqlConnectionStringBuilder(Read(("DefaultConnection", Database)));

        result.Database.ShouldBe("netcommerce");
        result.ApplicationName.ShouldBe("netcommerce-ordering");
        result.MaxPoolSize.ShouldBe(15);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MissingConnectionString_ShouldBeRefused(string? value) =>
        Should.Throw<InvalidOperationException>(() => Read(("DefaultConnection", value)))
            .Message.ShouldContain("DefaultConnection");

    [Fact]
    public void LeftoverModuleConnectionString_ShouldBeRefusedByName() =>
        Should.Throw<InvalidOperationException>(() => Read(("DefaultConnection", Database), ("PaymentsDb", Database)))
            .Message.ShouldContain("PaymentsDb");

    private static string Read(params (string Name, string? Value)[] connectionStrings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(connectionStrings.ToDictionary(c => $"ConnectionStrings:{c.Name}", c => c.Value))
            .Build();
        return NetCommerceDatabase.GetConnectionString(configuration, "ordering", maxPoolSize: 15);
    }
}
