using Dapper;
using PortFlow.Billing.Api;
using PortFlow.Identity.Api;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Web;

namespace PortFlow.Billing;

public sealed class BillingCustomerQuery(DbSession session) : IPaymentSheetQuery
{
    private const string Columns = """
        id AS "Id", number AS "Number", status AS "Status",
        grand_total AS "Total", currency AS "Currency"
        """;

    public async Task<CustomerPaymentSheets> OverviewByCustomerAsync(
        Guid customerId, ICurrentUser actor, CancellationToken ct = default)
    {
        EnsureCanRead(actor);
        var connection = await session.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT count(*) FROM billing.payment_sheet WHERE customer_id = @customerId;
            SELECT {Columns} FROM billing.payment_sheet
            WHERE customer_id = @customerId
            ORDER BY created_at DESC, id DESC
            LIMIT 5;
            SELECT currency AS "Currency",
                   sum(CASE WHEN kind = 'ADJUSTMENT' AND adjustment_effect = 'CREDIT'
                            THEN -grand_total ELSE grand_total END) AS "Total"
            FROM billing.payment_sheet
            WHERE customer_id = @customerId AND status = 'ISSUED'
            GROUP BY currency;
            """, new { customerId }, session.Transaction, cancellationToken: ct));

        var total = await results.ReadSingleAsync<long>();
        var latest = (await results.ReadAsync<CustomerPaymentSheet>()).AsList();
        var issuedByCurrency = (await results.ReadAsync<CurrencySubtotal>()).AsList();

        Money? outstanding = issuedByCurrency.Count == 1
            ? new Money(Math.Max(0m, issuedByCurrency[0].Total), issuedByCurrency[0].Currency)
            : null;

        return new CustomerPaymentSheets(total, outstanding, latest);
    }

    public async Task<PageResponse<CustomerPaymentSheet>> ListByCustomerAsync(
        Guid customerId, ICurrentUser actor, int page, int size, CancellationToken ct = default)
    {
        EnsureCanRead(actor);
        if (page < 0 || size is < 1 or > 100 || (long)page * size > int.MaxValue)
            throw new DomainException(SysErrorCode.SYS_VALIDATION, "Invalid pagination");

        var connection = await session.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition($"""
            SELECT count(*) FROM billing.payment_sheet WHERE customer_id = @customerId;
            SELECT {Columns} FROM billing.payment_sheet
            WHERE customer_id = @customerId
            ORDER BY created_at DESC, id DESC
            LIMIT @size OFFSET @offset;
            """, new { customerId, size, offset = (long)page * size }, session.Transaction, cancellationToken: ct));

        var total = await results.ReadSingleAsync<long>();
        var items = (await results.ReadAsync<CustomerPaymentSheet>()).AsList();
        return new PageResponse<CustomerPaymentSheet>(items, total, page, size);
    }

    private static void EnsureCanRead(ICurrentUser actor)
    {
        if (!actor.IsSystem && !actor.Permissions.Contains(Permission.PAYMENT_SHEET_READ))
            throw new DomainException(SysErrorCode.SYS_FORBIDDEN);
    }

    private sealed class CurrencySubtotal
    {
        public string Currency { get; set; } = "";
        public decimal Total { get; set; }
    }
}
