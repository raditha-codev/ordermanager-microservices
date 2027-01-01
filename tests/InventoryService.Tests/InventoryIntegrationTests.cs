using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using InventoryService.Api.Controllers;
using InventoryService.Api.Data;
using InventoryService.Api.Health;
using InventoryService.Api.Models;
using InventoryService.Api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prometheus;
using Testcontainers.PostgreSql;
using Xunit;

namespace InventoryService.Tests;

public sealed class InventoryPostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("inventory_test")
        .WithUsername("postgres")
        .WithPassword("postgres")
        .Build();

    private WebApplication _app = null!;
    public HttpClient Client { get; private set; } = null!;
    public IServiceProvider Services => _app.Services;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        var port = GetFreeTcpPort();
        var baseUri = new Uri($"http://127.0.0.1:{port}");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(baseUri.ToString());
        builder.Services.AddDbContext<InventoryDbContext>(options =>
            options.UseNpgsql(_postgres.GetConnectionString()));
        builder.Services.AddScoped<InventoryManagementService>();
        builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
        builder.Services.AddControllers().AddApplicationPart(typeof(InventoryController).Assembly);

        _app = builder.Build();

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            db.Database.EnsureCreated();
        }

        _app.UseHttpMetrics();
        _app.MapControllers();
        _app.MapHealthChecks("/health");
        _app.MapMetrics("/metrics");

        await _app.StartAsync();
        Client = new HttpClient { BaseAddress = baseUri };
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

public class InventoryIntegrationTests : IClassFixture<InventoryPostgresFixture>
{
    private readonly InventoryPostgresFixture _fixture;

    public InventoryIntegrationTests(InventoryPostgresFixture fixture)
    {
        _fixture = fixture;
    }

    private async Task SeedItemAsync(InventoryItem item)
    {
        using var scope = _fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        db.InventoryItems.Add(item);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Reserve_UnderHighConcurrency_NeverOversells()
    {
        const int productId = 101;
        const int initialStock = 10;
        const int concurrentRequests = 25;

        await SeedItemAsync(new InventoryItem
        {
            ProductId = productId,
            QuantityOnHand = initialStock,
            ReorderLevel = 5,
            WarehouseLocation = "C-01"
        });

        var tasks = Enumerable.Range(0, concurrentRequests)
            .Select(_ => _fixture.Client.PostAsJsonAsync("/api/inventory/reserve", new { productId, quantity = 1 }))
            .ToArray();

        var responses = await Task.WhenAll(tasks);

        var okCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        var conflictCount = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);

        Assert.Equal(initialStock, okCount);
        Assert.Equal(concurrentRequests - initialStock, conflictCount);

        var finalItem = await _fixture.Client.GetFromJsonAsync<InventoryItem>($"/api/inventory/{productId}");
        Assert.NotNull(finalItem);
        Assert.Equal(0, finalItem!.QuantityOnHand);
    }

    [Fact]
    public async Task Restock_IncrementsQuantityAndUpdatesLastRestocked()
    {
        const int productId = 102;
        var initialTimestamp = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        await SeedItemAsync(new InventoryItem
        {
            ProductId = productId,
            QuantityOnHand = 5,
            ReorderLevel = 10,
            WarehouseLocation = "R-01",
            LastRestocked = initialTimestamp
        });

        var response = await _fixture.Client.PostAsJsonAsync($"/api/inventory/{productId}/restock", new { quantity = 20 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var updated = await response.Content.ReadFromJsonAsync<InventoryItem>();
        Assert.NotNull(updated);
        Assert.Equal(25, updated!.QuantityOnHand);
        Assert.True(updated.LastRestocked > initialTimestamp);
    }

    [Fact]
    public async Task GetLowStock_ReturnsOnlyItemsAtOrBelowReorderLevel()
    {
        await SeedItemAsync(new InventoryItem { ProductId = 103, QuantityOnHand = 5, ReorderLevel = 10, WarehouseLocation = "L-01" });
        await SeedItemAsync(new InventoryItem { ProductId = 104, QuantityOnHand = 10, ReorderLevel = 10, WarehouseLocation = "L-02" });
        await SeedItemAsync(new InventoryItem { ProductId = 105, QuantityOnHand = 50, ReorderLevel = 10, WarehouseLocation = "L-03" });

        var lowStock = await _fixture.Client.GetFromJsonAsync<List<InventoryItem>>("/api/inventory/low-stock");
        Assert.NotNull(lowStock);

        var productIds = lowStock!.Select(i => i.ProductId).ToHashSet();
        Assert.Contains(103, productIds);
        Assert.Contains(104, productIds);
        Assert.DoesNotContain(105, productIds);
    }

    [Fact]
    public async Task Release_RestoresReservedStock()
    {
        const int productId = 106;
        await SeedItemAsync(new InventoryItem
        {
            ProductId = productId,
            QuantityOnHand = 20,
            ReorderLevel = 5,
            WarehouseLocation = "S-01"
        });

        var reserveResp = await _fixture.Client.PostAsJsonAsync("/api/inventory/reserve", new { productId, quantity = 7 });
        Assert.Equal(HttpStatusCode.OK, reserveResp.StatusCode);

        var releaseResp = await _fixture.Client.PostAsJsonAsync("/api/inventory/release", new { productId, quantity = 7 });
        Assert.Equal(HttpStatusCode.OK, releaseResp.StatusCode);

        var item = await releaseResp.Content.ReadFromJsonAsync<InventoryItem>();
        Assert.NotNull(item);
        Assert.Equal(20, item!.QuantityOnHand);
    }

    [Fact]
    public async Task HealthAndMetricsEndpoints_ReturnExpectedResponses()
    {
        var healthResponse = await _fixture.Client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
        Assert.Equal("Healthy", await healthResponse.Content.ReadAsStringAsync());

        var metricsResponse = await _fixture.Client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);
        var metricsBody = await metricsResponse.Content.ReadAsStringAsync();
        Assert.Contains("http_requests", metricsBody);
    }
}
