using InventoryService.Api.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InventoryService.Api.Health;

public class DatabaseHealthCheck : IHealthCheck
{
    private readonly InventoryDbContext _context;

    public DatabaseHealthCheck(InventoryDbContext context)
    {
        _context = context;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _context.Database.CanConnectAsync(cancellationToken);
            return canConnect
                ? HealthCheckResult.Healthy("Database connection is healthy.")
                : HealthCheckResult.Unhealthy("Cannot connect to inventory database.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Database health check failed.", ex);
        }
    }
}
