using System.Text.Json;
using System.Text.Json.Serialization;
using NodaTime;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Domain;
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(PriceChange), "PRICE_CHANGE")]
[JsonDerivedType(typeof(Extension), "EXTENSION")]
[JsonDerivedType(typeof(PaymentTermsChange), "PAYMENT_TERMS")]
[JsonDerivedType(typeof(ServiceAddition), "SERVICE_ADDITION")]
public abstract record AddendumChanges
{
    [JsonIgnore]
    public abstract AddendumType Type { get; }

    public abstract void Validate();
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    protected static void Invalid(string detail) => throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, detail);
}

public sealed record Extension(LocalDate? NewEffectiveTo) : AddendumChanges
{
    [JsonIgnore]
    public override AddendumType Type => AddendumType.EXTENSION;

    public override void Validate()
    {
        if (NewEffectiveTo is null)
            Invalid("Missing new end date (newEffectiveTo)");
    }
}

public sealed record PaymentTermsChange(int? PaymentDays, string? Method, string? Note) : AddendumChanges
{
    [JsonIgnore]
    public override AddendumType Type => AddendumType.PAYMENT_TERMS;

    public PaymentTerms ToTerms() => new(PaymentDays ?? 0, Method!, Note);
    public override void Validate()
    {
        if (PaymentDays is null)
            Invalid("Payment days are missing");
        try
        {
            ToTerms();
        }
        catch (DomainException ex)
        {
            Invalid(ex.Message);
        }
    }
}

public sealed record PriceLine
{
    public string ServiceCode { get; init; }
    public decimal? UnitPrice { get; init; }
    public string Currency { get; init; }

    [JsonConstructor]
    public PriceLine(string serviceCode, decimal? unitPrice, string currency)
    {
        ServiceCode = serviceCode?.Trim().ToUpperInvariant()!;
        UnitPrice = unitPrice;
        Currency = currency ?? "VND";
    }
}

public sealed record PriceChange(IReadOnlyList<PriceLine>? Lines) : AddendumChanges
{
    [JsonIgnore]
    public override AddendumType Type => AddendumType.PRICE_CHANGE;

    public override void Validate()
    {
        if (Lines is null || Lines.Count == 0)
            Invalid("At least one price change line is required");
        if (Lines!.Any(l => string.IsNullOrWhiteSpace(l.ServiceCode) || l.UnitPrice is null || l.UnitPrice < 0))
            Invalid("Each line requires a service code and a unit price ≥ 0");
        if (Lines.Select(l => l.ServiceCode).Distinct().Count() != Lines.Count)
            Invalid("Duplicate service code in price change lines");
    }
}

public sealed record ServiceAddition(IReadOnlyList<ServiceRequest>? Services) : AddendumChanges
{
    [JsonIgnore]
    public override AddendumType Type => AddendumType.SERVICE_ADDITION;

    public override void Validate()
    {
        if (Services is null || Services.Count == 0 || Services.Any(s => string.IsNullOrWhiteSpace(s.ServiceCode)))
            Invalid("At least one service with a code is required");
        if (Services!.Select(s => s.ServiceCode).Distinct().Count() != Services.Count)
            Invalid("Duplicate service code");
    }
}

public static class AddendumChangesJson
{
    private static readonly JsonSerializerOptions Options = new(JsonConfig.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowOutOfOrderMetadataProperties = true
    };
    public static AddendumChanges FromRequest(AddendumType? type, Dictionary<string, JsonElement>? raw)
    {
        if (type is null || raw is null)
            throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Addendum type or change content is missing");
        if (raw.TryGetValue("type", out var declared) && declared.ValueKind != JsonValueKind.Null && declared.ToString() != type.ToString())
            throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, $"changes.type ({declared}) differs from addendum type {type}");
        var typed = new Dictionary<string, JsonElement>
        {
            {
                "type",
                JsonSerializer.SerializeToElement(type.ToString())
            }
        };
        foreach (var pair in raw.Where(p => p.Key != "type"))
            typed[pair.Key] = pair.Value;
        var result = Read(JsonSerializer.Serialize(typed, Options));
        result.Validate();
        return result;
    }

    public static AddendumChanges Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<AddendumChanges>(json, Options) ?? throw new JsonException("Missing changes");
        }
        catch (JsonException ex)
        {
            throw new DomainException(AddendumErrorCode.ADD_INVALID_CHANGES, "Change content has an invalid structure: " + ex.Message);
        }
    }

    public static string Write(AddendumChanges changes) => JsonSerializer.Serialize(changes, Options);
}
