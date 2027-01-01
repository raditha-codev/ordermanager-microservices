using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using InventoryService.Api.Controllers;
using InventoryService.Api.Data;
using InventoryService.Api.Health;
using InventoryService.Api.Models;
using InventoryService.Api.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PactNet.Infrastructure.Outputters;
using PactNet.Verifier;
using Xunit;
using Xunit.Abstractions;

namespace InventoryService.Tests;

public class InventoryProviderPactTests : IAsyncLifetime
{
    private readonly ITestOutputHelper _output;
    private readonly string _dbPath;
    private WebApplication _app = null!;
    private Uri _serverUri = null!;

    public InventoryProviderPactTests(ITestOutputHelper output)
    {
        _output = output;
        _dbPath = Path.Combine(Path.GetTempPath(), $"inventory-pact-{Guid.NewGuid():N}.db");
    }

    public async Task InitializeAsync()
    {
        var port = GetFreeTcpPort();
        _serverUri = new Uri($"http://127.0.0.1:{port}");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(_serverUri.ToString());
        builder.Services.AddDbContext<InventoryDbContext>(options =>
            options.UseSqlite($"Data Source={_dbPath}"));
        builder.Services.AddScoped<InventoryManagementService>();
        builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
        builder.Services.AddControllers().AddApplicationPart(typeof(InventoryController).Assembly);

        _app = builder.Build();

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            db.Database.EnsureCreated();
        }

        _app.MapPost("/provider-states", async (HttpContext ctx) =>
        {
            var body = await JsonSerializer.DeserializeAsync<ProviderStatePayload>(
                ctx.Request.Body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            using var scope = _app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            db.InventoryItems.RemoveRange(db.InventoryItems);
            await db.SaveChangesAsync();

            switch (body?.State)
            {
                case "inventory exists for product 1 with quantity 50":
                    db.InventoryItems.Add(new InventoryItem
                    {
                        Id = 1,
                        ProductId = 1,
                        QuantityOnHand = 50,
                        ReorderLevel = 10,
                        WarehouseLocation = "A-01",
                        LastRestocked = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    });
                    await db.SaveChangesAsync();
                    break;

                case "inventory exists for product 1 with quantity 45":
                    db.InventoryItems.Add(new InventoryItem
                    {
                        Id = 1,
                        ProductId = 1,
                        QuantityOnHand = 45,
                        ReorderLevel = 10,
                        WarehouseLocation = "A-01",
                        LastRestocked = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    });
                    await db.SaveChangesAsync();
                    break;

                case "no inventory exists for product 999":
                    break;
            }

            return Results.Ok();
        });

        _app.MapControllers();
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (File.Exists(_dbPath))
            File.Delete(_dbPath);
    }

    [Fact]
    public void EnsureInventoryServiceHonoursPactWithOrderManagerApi()
    {
        var pactPath = Path.Combine(AppContext.BaseDirectory, "pacts", "OrderManager.Api-InventoryService.json");
        Assert.True(File.Exists(pactPath), $"Pact file not found at {pactPath}");

        var config = new PactVerifierConfig
        {
            Outputters = new List<IOutput> { new XUnitOutput(_output) }
        };

        using var verifier = new PactVerifier("InventoryService", config);
        verifier
            .WithHttpEndpoint(_serverUri)
            .WithFileSource(new FileInfo(pactPath))
            .WithProviderStateUrl(new Uri(_serverUri, "/provider-states"))
            .Verify();
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class ProviderStatePayload
    {
        public string? State { get; set; }
    }

    private sealed class XUnitOutput : IOutput
    {
        private readonly ITestOutputHelper _output;

        public XUnitOutput(ITestOutputHelper output) => _output = output;

        public void WriteLine(string line) => _output.WriteLine(line);
    }
}
