using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PactNet.Infrastructure.Outputters;
using PactNet.Verifier;
using ProductService.Api.Controllers;
using ProductService.Api.Data;
using ProductService.Api.Health;
using ProductService.Api.Models;
using ProductService.Api.Services;
using Xunit;
using Xunit.Abstractions;

namespace ProductService.Tests;

public class ProductProviderPactTests : IAsyncLifetime
{
    private readonly ITestOutputHelper _output;
    private readonly string _dbPath;
    private WebApplication _app = null!;
    private Uri _serverUri = null!;

    public ProductProviderPactTests(ITestOutputHelper output)
    {
        _output = output;
        _dbPath = Path.Combine(Path.GetTempPath(), $"product-pact-{Guid.NewGuid():N}.db");
    }

    public async Task InitializeAsync()
    {
        var port = GetFreeTcpPort();
        _serverUri = new Uri($"http://127.0.0.1:{port}");

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(_serverUri.ToString());
        builder.Services.AddDbContext<ProductDbContext>(options =>
            options.UseSqlite($"Data Source={_dbPath}"));
        builder.Services.AddScoped<ProductCatalogService>();
        builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
        builder.Services.AddControllers().AddApplicationPart(typeof(ProductsController).Assembly);

        _app = builder.Build();

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProductDbContext>();
            db.Database.EnsureCreated();
        }

        _app.MapPost("/provider-states", async (HttpContext ctx) =>
        {
            var body = await JsonSerializer.DeserializeAsync<ProviderStatePayload>(
                ctx.Request.Body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            using var scope = _app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ProductDbContext>();
            db.Products.RemoveRange(db.Products);
            await db.SaveChangesAsync();

            switch (body?.State)
            {
                case "product 1 exists":
                    db.Products.Add(new Product
                    {
                        Id = 1,
                        Name = "Widget A",
                        Description = "Standard widget",
                        Category = "Widgets",
                        Price = 9.99m,
                        Sku = "WGT-001",
                        CreatedAt = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    });
                    await db.SaveChangesAsync();
                    break;

                case "no product exists with id 999":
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
    public void EnsureProductServiceHonoursPactWithOrderManagerApi()
    {
        var pactPath = Path.Combine(AppContext.BaseDirectory, "pacts", "OrderManager.Api-ProductService.json");
        Assert.True(File.Exists(pactPath), $"Pact file not found at {pactPath}");

        var config = new PactVerifierConfig
        {
            Outputters = new List<IOutput> { new XUnitOutput(_output) }
        };

        using var verifier = new PactVerifier("ProductService", config);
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
