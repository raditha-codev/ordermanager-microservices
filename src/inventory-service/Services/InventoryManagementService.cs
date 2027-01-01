using InventoryService.Api.Data;
using InventoryService.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace InventoryService.Api.Services;

public enum ReserveOutcome
{
    Success,
    NotFound,
    InsufficientStock
}

public record ReserveResult(ReserveOutcome Outcome, InventoryItem? Item = null);

public class InventoryManagementService
{
    private readonly InventoryDbContext _context;

    public InventoryManagementService(InventoryDbContext context)
    {
        _context = context;
    }

    public async Task<List<InventoryItem>> GetAllInventoryAsync(CancellationToken ct = default)
    {
        return await _context.InventoryItems
            .AsNoTracking()
            .OrderBy(i => i.Id)
            .ToListAsync(ct);
    }

    public async Task<InventoryItem?> GetInventoryByProductIdAsync(int productId, CancellationToken ct = default)
    {
        return await _context.InventoryItems
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.ProductId == productId, ct);
    }

    public async Task<List<InventoryItem>> GetLowStockItemsAsync(CancellationToken ct = default)
    {
        return await _context.InventoryItems
            .AsNoTracking()
            .Where(i => i.QuantityOnHand <= i.ReorderLevel)
            .OrderBy(i => i.Id)
            .ToListAsync(ct);
    }

    public async Task<InventoryItem?> RestockAsync(int productId, int quantity, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var rowsAffected = await _context.InventoryItems
            .Where(i => i.ProductId == productId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.QuantityOnHand, i => i.QuantityOnHand + quantity)
                .SetProperty(i => i.LastRestocked, now), ct);

        if (rowsAffected == 0)
            return null;

        return await _context.InventoryItems
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.ProductId == productId, ct);
    }

    public async Task<ReserveResult> ReserveAsync(int productId, int quantity, CancellationToken ct = default)
    {
        var rowsAffected = await _context.InventoryItems
            .Where(i => i.ProductId == productId && i.QuantityOnHand >= quantity)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.QuantityOnHand, i => i.QuantityOnHand - quantity), ct);

        if (rowsAffected > 0)
        {
            var updated = await _context.InventoryItems
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.ProductId == productId, ct);
            return new ReserveResult(ReserveOutcome.Success, updated);
        }

        var exists = await _context.InventoryItems
            .AsNoTracking()
            .AnyAsync(i => i.ProductId == productId, ct);

        return new ReserveResult(exists ? ReserveOutcome.InsufficientStock : ReserveOutcome.NotFound);
    }

    public async Task<InventoryItem?> ReleaseAsync(int productId, int quantity, CancellationToken ct = default)
    {
        var rowsAffected = await _context.InventoryItems
            .Where(i => i.ProductId == productId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.QuantityOnHand, i => i.QuantityOnHand + quantity), ct);

        if (rowsAffected == 0)
            return null;

        return await _context.InventoryItems
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.ProductId == productId, ct);
    }
}
