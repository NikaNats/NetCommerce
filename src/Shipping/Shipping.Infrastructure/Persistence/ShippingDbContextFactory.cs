#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using NetCommerce.Kernel.EfCore.Persistence;

namespace NetCommerce.Shipping.Infrastructure.Persistence;

/// <summary>
///     Design-time factory for <see cref="ShippingDbContext" /> (dotnet ef migrations).
///     Reads the connection string from <c>ConnectionStrings__DefaultConnection</c>,
///     falling back to a local-dev default that is never contacted by
///     <c>migrations add</c> (model/snapshot generation only).
/// </summary>
public sealed class ShippingDbContextFactory : IDesignTimeDbContextFactory<ShippingDbContext>
{
    public ShippingDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? "Host=localhost;Database=netcommerce;Username=postgres;Password=postgres";
        var options = new DbContextOptionsBuilder<ShippingDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new ShippingDbContext(options, new DesignTimeTenantContext());
    }
}
