using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductService.Api.Controllers;
using ProductService.Api.Data;
using ProductService.Api.Health;
using ProductService.Api.Models;
using ProductService.Api.Services;
using Prometheus;
using Testcontainers.PostgreSql;
using Xunit;

namespace ProductService.Tests;

public sealed class ProductPostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("products_test")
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
        builder.Services.AddDbContext<ProductDbContext>(options =>
            options.UseNpgsql(_postgres.GetConnectionString()));
        builder.Services.AddScoped<ProductCatalogService>();
        builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
        builder.Services.AddControllers().AddApplicationPart(typeof(ProductsController).Assembly);

        _app = builder.Build();

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProductDbContext>();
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

public class ProductIntegrationTests : IClassFixture<ProductPostgresFixture>
{
    private readonly ProductPostgresFixture _fixture;

    public ProductIntegrationTests(ProductPostgresFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task CreateAndGetProduct_PersistsAndReturnsByIdAndList()
    {
        var newProduct = new Product
        {
            Name = "Sprocket Pro",
            Description = "Heavy-duty sprocket",
            Category = "Sprockets",
            Price = 34.50m,
            Sku = "SPK-001"
        };

        var createResponse = await _fixture.Client.PostAsJsonAsync("/api/products", newProduct);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        var created = await createResponse.Content.ReadFromJsonAsync<Product>();
        Assert.NotNull(created);
        Assert.True(created!.Id > 0);
        Assert.Equal("SPK-001", created.Sku);
        Assert.Equal(34.50m, created.Price);

        var fetched = await _fixture.Client.GetFromJsonAsync<Product>($"/api/products/{created.Id}");
        Assert.NotNull(fetched);
        Assert.Equal(created.Id, fetched!.Id);
        Assert.Equal("Sprocket Pro", fetched.Name);

        var all = await _fixture.Client.GetFromJsonAsync<List<Product>>("/api/products");
        Assert.NotNull(all);
        Assert.Contains(all!, p => p.Id == created.Id && p.Sku == "SPK-001");
    }

    [Fact]
    public async Task GetByCategory_ReturnsOnlyMatchingCategory()
    {
        var p1 = new Product { Name = "Bolt M6", Description = "Steel bolt", Category = "Fasteners", Price = 1.25m, Sku = "FST-001" };
        var p2 = new Product { Name = "Nut M6", Description = "Steel nut", Category = "Fasteners", Price = 0.75m, Sku = "FST-002" };
        var p3 = new Product { Name = "Wrench 10mm", Description = "Chrome wrench", Category = "Tools", Price = 12.00m, Sku = "TLS-001" };

        Assert.Equal(HttpStatusCode.Created, (await _fixture.Client.PostAsJsonAsync("/api/products", p1)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _fixture.Client.PostAsJsonAsync("/api/products", p2)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _fixture.Client.PostAsJsonAsync("/api/products", p3)).StatusCode);

        var fasteners = await _fixture.Client.GetFromJsonAsync<List<Product>>("/api/products/category/Fasteners");
        Assert.NotNull(fasteners);
        Assert.Equal(2, fasteners!.Count);
        Assert.All(fasteners, p => Assert.Equal("Fasteners", p.Category));
    }

    [Fact]
    public async Task CreateProduct_WithDuplicateSku_ReturnsConflict()
    {
        const string sku = "DUP-001";
        var payload = new Product
        {
            Name = "Unique Item",
            Description = "First",
            Category = "Duplicates",
            Price = 10.00m,
            Sku = sku
        };

        var tasks = Enumerable.Range(0, 10)
            .Select(_ => _fixture.Client.PostAsJsonAsync("/api/products", payload))
            .ToArray();

        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task CreateProduct_WithInvalidInput_ReturnsBadRequest()
    {
        var missingName = new Product { Name = "", Sku = "INV-001", Price = 5.00m };
        var negativePrice = new Product { Name = "Bad Price", Sku = "INV-002", Price = -1.00m };

        Assert.Equal(HttpStatusCode.BadRequest, (await _fixture.Client.PostAsJsonAsync("/api/products", missingName)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _fixture.Client.PostAsJsonAsync("/api/products", negativePrice)).StatusCode);
    }

    [Fact]
    public async Task GetById_WhenNotFound_Returns404()
    {
        var response = await _fixture.Client.GetAsync("/api/products/999999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CreateProduct_WithOffsetTimestampAndFractionalCents_NormalizesAndPersists()
    {
        var json = """
            {
              "name": "Precision Part",
              "description": "Offset timestamp and fractional cent test",
              "category": "Parts/Accessories",
              "price": 19.995,
              "sku": "PRC-001",
              "createdAt": "2027-01-01T12:00:00+02:00"
            }
            """;
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        var createResponse = await _fixture.Client.PostAsync("/api/products", content);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        var created = await createResponse.Content.ReadFromJsonAsync<Product>();
        Assert.NotNull(created);
        Assert.Equal(20.00m, created!.Price);
        Assert.Equal(new DateTime(2027, 1, 1, 10, 0, 0, DateTimeKind.Utc), created.CreatedAt);

        var fetched = await _fixture.Client.GetFromJsonAsync<Product>($"/api/products/{created.Id}");
        Assert.NotNull(fetched);
        Assert.Equal(created.Price, fetched!.Price);

        var bySlashCategory = await _fixture.Client.GetFromJsonAsync<List<Product>>("/api/products/category/Parts/Accessories");
        Assert.NotNull(bySlashCategory);
        Assert.Contains(bySlashCategory!, p => p.Id == created.Id);

        var byEncodedCategory = await _fixture.Client.GetFromJsonAsync<List<Product>>("/api/products/category/Parts%2FAccessories");
        Assert.NotNull(byEncodedCategory);
        Assert.Contains(byEncodedCategory!, p => p.Id == created.Id);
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
