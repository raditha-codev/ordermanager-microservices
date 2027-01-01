using Microsoft.Extensions.Diagnostics.HealthChecks;
using ProductService.Api.Data;

namespace ProductService.Api.Health;

public class DatabaseHealthCheck : IHealthCheck
{
    private readonly ProductDbContext _context;

    public DatabaseHealthCheck(ProductDbContext context)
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
                : HealthCheckResult.Unhealthy("Cannot connect to product database.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Database health check failed.", ex);
        }
    }
}
