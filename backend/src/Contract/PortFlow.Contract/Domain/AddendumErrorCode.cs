using System.Net;
using PortFlow.Shared.Domain;

namespace PortFlow.Contract.Domain;
public static class AddendumErrorCode
{
    public static readonly ErrorCode ADD_NOT_FOUND = new("ADD_NOT_FOUND", HttpStatusCode.NotFound, "Addendum not found");
    public static readonly ErrorCode ADD_CONTRACT_NOT_ELIGIBLE = new("ADD_CONTRACT_NOT_ELIGIBLE", HttpStatusCode.Conflict, "Contract is not in a state that allows creating an addendum");
    public static readonly ErrorCode ADD_EXTENSION_WINDOW = new("ADD_EXTENSION_WINDOW", HttpStatusCode.Conflict, "Outside the permitted extension window");
    public static readonly ErrorCode ADD_EXTENSION_PENDING = new("ADD_EXTENSION_PENDING", HttpStatusCode.Conflict, "An extension addendum is already pending");
    public static readonly ErrorCode ADD_INVALID_CHANGES = new("ADD_INVALID_CHANGES", HttpStatusCode.UnprocessableContent, "Addendum changes are invalid");
    public static readonly ErrorCode ADD_EFFECTIVE_OUT_OF_CONTRACT = new("ADD_EFFECTIVE_OUT_OF_CONTRACT", HttpStatusCode.UnprocessableContent, "Addendum effective date is outside the contract's effective period");
    public static readonly ErrorCode ADD_NOT_EDITABLE = new("ADD_NOT_EDITABLE", HttpStatusCode.Conflict, "Only addenda in Draft or Revision Requested can be edited");
    public static readonly ErrorCode ADD_INVALID_STATE = new("ADD_INVALID_STATE", HttpStatusCode.Conflict, "Addendum state does not allow this operation");
    public static readonly ErrorCode ADD_ALREADY_IN_WORKFLOW = new("ADD_ALREADY_IN_WORKFLOW", HttpStatusCode.Conflict, "Addendum is already in the approval workflow");
}
