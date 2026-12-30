using PortFlow.Shared.Domain;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;

namespace PortFlow.Billing.Api;

public sealed record CustomerPaymentSheet(Guid Id, string Number, string Status, decimal Total, string Currency);
public sealed record CustomerPaymentSheets(long Total, Money? OutstandingTotal, IReadOnlyList<CustomerPaymentSheet> Latest);

/// <summary>Implemented by F07. Do not sum different currencies; use null when a single outstanding total is undefined.</summary>
public interface IPaymentSheetQuery
{
    Task<CustomerPaymentSheets> OverviewByCustomerAsync(Guid customerId, ICurrentUser actor, CancellationToken ct = default);
    Task<PageResponse<CustomerPaymentSheet>> ListByCustomerAsync(Guid customerId, ICurrentUser actor, int page, int size, CancellationToken ct = default);
}
