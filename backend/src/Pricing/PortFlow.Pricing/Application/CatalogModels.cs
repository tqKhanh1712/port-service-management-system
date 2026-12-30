namespace PortFlow.Pricing.Application;

public sealed record GroupInput(string? Code, string? Name);

public sealed record ServiceInput(
    string? Code,
    string? Name,
    string? GroupCode,
    string? Uom,
    decimal DefaultTaxRate,
    bool MandatoryDefault);
