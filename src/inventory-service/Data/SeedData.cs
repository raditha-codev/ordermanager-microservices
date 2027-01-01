using InventoryService.Api.Models;

namespace InventoryService.Api.Data;

public static class SeedData
{
    public static void Initialize(InventoryDbContext context, bool seedSampleData = true)
    {
        context.Database.EnsureCreated();

        if (!seedSampleData || context.InventoryItems.Any())
            return;

        var inventoryItems = Enumerable.Range(1, 5).Select(i => new InventoryItem
        {
            ProductId = i,
            QuantityOnHand = i * 50,
            ReorderLevel = 10,
            WarehouseLocation = $"A-{i:D2}"
        }).ToArray();

        context.InventoryItems.AddRange(inventoryItems);
        context.SaveChanges();
    }
}
