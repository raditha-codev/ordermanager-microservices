using Microsoft.AspNetCore.Mvc;
using ProductService.Api.Models;
using ProductService.Api.Services;

namespace ProductService.Api.Controllers;

[ApiController]
[Route("api/products")]
public class ProductsController : ControllerBase
{
    private readonly ProductCatalogService _productService;

    public ProductsController(ProductCatalogService productService)
    {
        _productService = productService;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct)
        => Ok(await _productService.GetAllProductsAsync(ct));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct)
    {
        var product = await _productService.GetProductByIdAsync(id, ct);
        return product is null ? NotFound() : Ok(product);
    }

    [HttpGet("category/{*category}")]
    public async Task<IActionResult> GetByCategory(string category, CancellationToken ct)
        => Ok(await _productService.GetProductsByCategoryAsync(Uri.UnescapeDataString(category), ct));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] Product product, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(product.Name))
            return BadRequest(new { error = "Product name is required." });

        if (string.IsNullOrWhiteSpace(product.Sku))
            return BadRequest(new { error = "Product SKU is required." });

        if (product.Price < 0)
            return BadRequest(new { error = "Product price cannot be negative." });

        var result = await _productService.CreateProductAsync(product, ct);
        return result.Outcome switch
        {
            CreateProductOutcome.Success => CreatedAtAction(nameof(GetById), new { id = result.Product!.Id }, result.Product),
            CreateProductOutcome.DuplicateSku => Conflict(new { error = $"Product with SKU '{product.Sku}' already exists." }),
            _ => StatusCode(StatusCodes.Status500InternalServerError)
        };
    }
}
