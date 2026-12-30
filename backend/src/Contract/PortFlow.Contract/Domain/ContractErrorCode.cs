using System.Net;
using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Domain;
public static class ContractErrorCode
{
    public static readonly ErrorCode CTR_NOT_FOUND = new("CTR_NOT_FOUND", HttpStatusCode.NotFound, "Contract not found");
    public static readonly ErrorCode CTR_NOT_EDITABLE = new("CTR_NOT_EDITABLE", HttpStatusCode.Conflict, "Only contracts in Draft or Revision Requested can be edited");
    public static readonly ErrorCode CTR_INVALID_STATE = new("CTR_INVALID_STATE", HttpStatusCode.Conflict, "Contract state does not allow this operation");
    public static readonly ErrorCode CTR_CUSTOMER_NOT_ACTIVE = new("CTR_CUSTOMER_NOT_ACTIVE", HttpStatusCode.Conflict, "Customer does not exist or is suspended");
    public static readonly ErrorCode CTR_INVALID_DATE_RANGE = new("CTR_INVALID_DATE_RANGE", HttpStatusCode.UnprocessableContent, "Start date must be before or equal to end date");
    public static readonly ErrorCode CTR_ATTACHMENT_REQUIRED = new("CTR_ATTACHMENT_REQUIRED", HttpStatusCode.UnprocessableContent, "At least one attachment is required");
    public static readonly ErrorCode CTR_REQUIRED_CONTENT_MISSING = new("CTR_REQUIRED_CONTENT_MISSING", HttpStatusCode.UnprocessableContent, "Required content is missing for submission");
    public static readonly ErrorCode CTR_UNKNOWN_SERVICE = new("CTR_UNKNOWN_SERVICE", HttpStatusCode.UnprocessableContent, "Service code is not in the catalog");
    public static readonly ErrorCode CTR_DELETE_NOT_ALLOWED = new("CTR_DELETE_NOT_ALLOWED", HttpStatusCode.Conflict, "Only a Draft contract that has never been submitted can be deleted");
    public static readonly ErrorCode CTR_CANCEL_REASON_REQUIRED = new("CTR_CANCEL_REASON_REQUIRED", HttpStatusCode.UnprocessableContent, "Cancellation reason is required");
    public static readonly ErrorCode CTR_CLONE_NOT_ALLOWED = new("CTR_CLONE_NOT_ALLOWED", HttpStatusCode.Conflict, "Contract cannot be cloned in this state");
    public static readonly ErrorCode CTR_CRITICAL_FIELD_READONLY = new("CTR_CRITICAL_FIELD_READONLY", HttpStatusCode.Conflict, "Critical terms can only be changed through an addendum");
    public static readonly ErrorCode CTR_ALREADY_IN_WORKFLOW = new("CTR_ALREADY_IN_WORKFLOW", HttpStatusCode.Conflict, "Contract is already in the approval workflow");
    public static readonly ErrorCode CTR_VERSION_CONFLICT = new("CTR_VERSION_CONFLICT", HttpStatusCode.Conflict, "Contract was updated by another user");
}
