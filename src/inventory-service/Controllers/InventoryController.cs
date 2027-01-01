using InventoryService.Api.Models;
using InventoryService.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace InventoryService.Api.Controllers;

[ApiController]
[Route("api/inventory")]
public class InventoryController : ControllerBase
{
    private readonly InventoryManagementService _inventoryService;

    public InventoryController(InventoryManagementService inventoryService)
    {
        _inventoryService = inventoryService;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct)
        => Ok(await _inventoryService.GetAllInventoryAsync(ct));

    [HttpGet("{productId:int}")]
    [HttpGet("product/{productId:int}")]
    public async Task<IActionResult> GetByProduct(int productId, CancellationToken ct)
    {
        var item = await _inventoryService.GetInventoryByProductIdAsync(productId, ct);
        return item is null ? NotFound() : Ok(item);
    }

    [HttpGet("low-stock")]
    public async Task<IActionResult> GetLowStock(CancellationToken ct)
        => Ok(await _inventoryService.GetLowStockItemsAsync(ct));

    [HttpPost("{productId:int}/restock")]
    [HttpPost("product/{productId:int}/restock")]
    public async Task<IActionResult> Restock(int productId, [FromBody] RestockRequest request, CancellationToken ct)
    {
        if (request.Quantity <= 0)
            return BadRequest(new { error = "Quantity must be greater than zero." });

        var item = await _inventoryService.RestockAsync(productId, request.Quantity, ct);
        return item is null ? NotFound(new { error = $"No inventory record for product {productId}." }) : Ok(item);
    }

    [HttpPost("reserve")]
    public async Task<IActionResult> Reserve([FromBody] ReserveRequest request, CancellationToken ct)
    {
        if (request.Quantity <= 0)
            return BadRequest(new { error = "Quantity must be greater than zero." });

        var result = await _inventoryService.ReserveAsync(request.ProductId, request.Quantity, ct);
        return result.Outcome switch
        {
            ReserveOutcome.Success => Ok(result.Item),
            ReserveOutcome.NotFound => NotFound(new { error = $"No inventory record for product {request.ProductId}." }),
            ReserveOutcome.InsufficientStock => Conflict(new { error = $"Insufficient stock for product {request.ProductId}." }),
            _ => StatusCode(StatusCodes.Status500InternalServerError)
        };
    }

    [HttpPost("release")]
    public async Task<IActionResult> Release([FromBody] ReleaseRequest request, CancellationToken ct)
    {
        if (request.Quantity <= 0)
            return BadRequest(new { error = "Quantity must be greater than zero." });

        var item = await _inventoryService.ReleaseAsync(request.ProductId, request.Quantity, ct);
        return item is null ? NotFound(new { error = $"No inventory record for product {request.ProductId}." }) : Ok(item);
    }
}
