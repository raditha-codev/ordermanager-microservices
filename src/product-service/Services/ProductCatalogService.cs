using Microsoft.EntityFrameworkCore;
using ProductService.Api.Data;
using ProductService.Api.Models;

namespace ProductService.Api.Services;

public enum CreateProductOutcome
{
    Success,
    DuplicateSku
}

public sealed record CreateProductResult(CreateProductOutcome Outcome, Product? Product);

public class ProductCatalogService
{
    private readonly ProductDbContext _context;

    public ProductCatalogService(ProductDbContext context)
    {
        _context = context;
    }

    public async Task<List<Product>> GetAllProductsAsync(CancellationToken ct = default)
    {
        return await _context.Products
            .AsNoTracking()
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
    }

    public async Task<Product?> GetProductByIdAsync(int id, CancellationToken ct = default)
    {
        return await _context.Products
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<List<Product>> GetProductsByCategoryAsync(string category, CancellationToken ct = default)
    {
        return await _context.Products
            .AsNoTracking()
            .Where(p => p.Category == category)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
    }

    public async Task<CreateProductResult> CreateProductAsync(Product product, CancellationToken ct = default)
    {
        var skuExists = await _context.Products.AnyAsync(p => p.Sku == product.Sku, ct);
        if (skuExists)
            return new CreateProductResult(CreateProductOutcome.DuplicateSku, null);

        product.Id = 0;
        product.Price = Math.Round(product.Price, 2, MidpointRounding.AwayFromZero);
        product.CreatedAt = product.CreatedAt == default
            ? DateTime.UtcNow
            : product.CreatedAt.Kind switch
            {
                DateTimeKind.Utc => product.CreatedAt,
                DateTimeKind.Local => product.CreatedAt.ToUniversalTime(),
                _ => DateTime.SpecifyKind(product.CreatedAt, DateTimeKind.Utc)
            };

        _context.Products.Add(product);
        try
        {
            await _context.SaveChangesAsync(ct);
            return new CreateProductResult(CreateProductOutcome.Success, product);
        }
        catch (DbUpdateException)
        {
            _context.Entry(product).State = EntityState.Detached;
            if (await _context.Products.AsNoTracking().AnyAsync(p => p.Sku == product.Sku, ct))
                return new CreateProductResult(CreateProductOutcome.DuplicateSku, null);

            throw;
        }
    }
}
