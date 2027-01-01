namespace InventoryService.Api.Models;

public record RestockRequest(int Quantity);

public record ReserveRequest(int ProductId, int Quantity);

public record ReleaseRequest(int ProductId, int Quantity);
