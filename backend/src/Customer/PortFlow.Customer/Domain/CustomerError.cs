using System.Net;
using PortFlow.Shared.Domain;

namespace PortFlow.Customer.Domain;

public static class CustomerError
{
    public static readonly ErrorCode CUS_NOT_FOUND = new(nameof(CUS_NOT_FOUND), HttpStatusCode.NotFound, "Customer not found");
    public static readonly ErrorCode CUS_TAX_CODE_DUPLICATE = new(nameof(CUS_TAX_CODE_DUPLICATE), HttpStatusCode.Conflict, "Tax code already exists");
    public static readonly ErrorCode CUS_TAX_CODE_INVALID = new(nameof(CUS_TAX_CODE_INVALID), HttpStatusCode.UnprocessableEntity, "Invalid tax code");
    public static readonly ErrorCode CUS_INVALID_STATE = new(nameof(CUS_INVALID_STATE), HttpStatusCode.Conflict, "Invalid customer state transition");
    public static readonly ErrorCode CUS_REASON_REQUIRED = new(nameof(CUS_REASON_REQUIRED), HttpStatusCode.UnprocessableEntity, "A valid reason is required");
    public static readonly ErrorCode CUS_SUSPENDED = new(nameof(CUS_SUSPENDED), HttpStatusCode.Conflict, "Customer is suspended");
    public static readonly ErrorCode CUS_VERSION_CONFLICT = new(nameof(CUS_VERSION_CONFLICT), HttpStatusCode.Conflict, "Customer has changed; reload before updating");
}
