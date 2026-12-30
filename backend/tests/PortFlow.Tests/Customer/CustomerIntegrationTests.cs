using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PortFlow.Contract.Infrastructure;
using PortFlow.Customer.Api;
using PortFlow.Identity.Infrastructure.Security;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Customer;

public sealed class CustomerIntegrationTests(IntegrationFixture fixture) : CustomerIntegrationTest(fixture)
{
    private const string Url = "/api/v1/customers";
    private static string Tax() => Random.Shared.NextInt64(1000000000, 9999999999).ToString();

    [Fact]
    public async Task Public_query_resolves_lookup_summary_and_transactional_guard_together()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        var code = customer.GetProperty("code").GetString()!;
        await ExecuteAsync("UPDATE customer.customer SET address='Customer address' WHERE id=@id", new { id });
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        Assert.Single(scope.ServiceProvider.GetServices<ICustomerQuery>());
        var query = scope.ServiceProvider.GetRequiredService<ICustomerQuery>();
        var summary = await query.GetSummaryAsync(id);
        Assert.NotNull(summary);
        Assert.Equal("Customer address", summary.Address);
        Assert.Equal("Representative", summary.RepresentativeName);
        Assert.Equal("Director", summary.RepresentativePosition);
        Assert.True(summary.Active);
        Assert.Equal(id, (await query.FindAsync(id))!.Id);
        Assert.Equal(id, Assert.Single(await query.SearchAsync(code, SeedUser.DEPT_KD)).Id);
        Assert.Empty(await query.SearchAsync(code, SeedUser.DEPT_PC));
        Assert.Null(await query.FindAsync(Guid.NewGuid()));
        Assert.Null(await query.GetSummaryAsync(Guid.NewGuid()));
        var tx = scope.ServiceProvider.GetRequiredService<ITransactionRunner>();
        await tx.ExecuteAsync(ct => query.EnsureCanSignNewContractAsync(id, ct));

        await ExecuteAsync("UPDATE customer.customer SET status='SUSPENDED',status_reason='Pending reconciliation' WHERE id=@id", new { id });
        Assert.Empty(await query.SearchAsync(code, SeedUser.DEPT_KD));
        Assert.Equal("SUSPENDED", (await query.FindAsync(id))!.Status);
        var error = await Assert.ThrowsAsync<DomainException>(() => tx.ExecuteAsync(ct => query.EnsureCanSignNewContractAsync(id, ct)));
        Assert.Equal("CUS_SUSPENDED", error.Code.Code);
    }

    [Fact]
    public async Task Summary_reads_legacy_customer_without_optional_pdf_fields()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        await ExecuteAsync("UPDATE customer.customer SET address=NULL,representative='{}'::jsonb WHERE id=@id", new { id });
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var summary = await scope.ServiceProvider.GetRequiredService<ICustomerQuery>().GetSummaryAsync(id);
        Assert.NotNull(summary);
        Assert.Null(summary.Address);
        Assert.Null(summary.RepresentativeName);
        Assert.Null(summary.RepresentativePosition);
    }

    [Fact]
    public async Task Create_normalizes_tax_code_generates_code_and_persists_snapshots_and_outbox()
    {
        var tax = Tax();
        var customer = await CreateAsync(tax[..4] + " " + tax[4..7] + "." + tax[7..]);
        var id = customer.GetProperty("id").GetGuid();
        Assert.Equal(tax, customer.GetProperty("taxCode").GetString());
        Assert.Matches("^KH[0-9]{6}$", customer.GetProperty("code").GetString()!);
        Assert.Equal("ACTIVE", customer.GetProperty("status").GetString());
        Assert.Equal(0, customer.GetProperty("version").GetInt64());
        Assert.Equal(SeedUser.DEPT_KD, customer.GetProperty("ownerDepartmentId").GetGuid());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM customer.history WHERE customer_id = @id AND action = 'CREATED'", new { id }));
        Assert.True(await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id",
            new { id = "%" + id + "%" }) >= 1);

        using var response = await ClientAs(SeedUser.SALES01).GetAsync(Url + "/" + id);
        Assert.Equal("\"0\"", response.Headers.ETag?.ToString());
        Assert.Equal(id, (await ReadJsonAsync(response)).GetProperty("id").GetGuid());
        var detail = await ReadJsonAsync(response);
        Assert.Equal(tax, detail.GetProperty("taxCode").GetString());
        Assert.Equal(SeedUser.DEPT_KD, detail.GetProperty("ownerDepartmentId").GetGuid());
        Assert.Equal(SeedUser.SALES01.Id, detail.GetProperty("createdBy").GetGuid());
    }

    [Fact]
    public async Task Duplicate_tax_code_is_detected_after_normalization_and_under_race()
    {
        var client = ClientAs(SeedUser.SALES01);
        var tax = Tax();
        using var one = Json(HttpMethod.Post, Url, Body(tax), Guid.NewGuid().ToString());
        using var two = Json(HttpMethod.Post, Url, Body(tax[..4] + "." + tax[4..]), Guid.NewGuid().ToString());
        var responses = await Task.WhenAll(client.SendAsync(one), client.SendAsync(two));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        var conflict = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("CUS_TAX_CODE_DUPLICATE", await ErrorCodeAsync(conflict));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM customer.customer WHERE tax_code = @tax", new { tax }));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM customer.history WHERE after_snapshot->>'taxCode' = @tax", new { tax }));
        foreach (var response in responses) response.Dispose();
    }

    [Fact]
    public async Task Same_idempotency_key_replays_and_different_payload_is_rejected()
    {
        var client = ClientAs(SeedUser.SALES01);
        var key = Guid.NewGuid().ToString();
        var body = Body(Tax());
        using var first = await client.SendAsync(Json(HttpMethod.Post, Url, body, key));
        using var replay = await client.SendAsync(Json(HttpMethod.Post, Url, body, key));
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        using var reused = await client.SendAsync(Json(HttpMethod.Post, Url, Body(Tax()), key));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal("SYS_IDEMPOTENCY_KEY_REUSED", await ErrorCodeAsync(reused));
    }

    [Fact]
    public async Task Update_requires_version_preserves_identifiers_and_records_diff()
    {
        var original = await CreateAsync(Tax());
        var id = original.GetProperty("id").GetGuid();
        var client = ClientAs(SeedUser.SALES01);
        var json = """{"name":"Updated company","address":"New address","code":"KH999999","taxCode":"0000000000","status":"SUSPENDED","ownerDepartmentId":"00000000-0000-0000-0000-000000000001"}""";
        using var request = Json(HttpMethod.Put, Url + "/" + id, json);
        request.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadJsonAsync(response);
        Assert.Equal(original.GetProperty("code").GetString(), updated.GetProperty("code").GetString());
        Assert.Equal(original.GetProperty("taxCode").GetString(), updated.GetProperty("taxCode").GetString());
        Assert.Equal("ACTIVE", updated.GetProperty("status").GetString());
        Assert.Equal(SeedUser.DEPT_KD, updated.GetProperty("ownerDepartmentId").GetGuid());
        Assert.Equal(1, updated.GetProperty("version").GetInt64());
        using var stale = Json(HttpMethod.Put, Url + "/" + id, json);
        stale.Headers.TryAddWithoutValidation("If-Match", "0");
        using var conflict = await client.SendAsync(stale);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("CUS_VERSION_CONFLICT", await ErrorCodeAsync(conflict));
        using var missing = await client.SendAsync(Json(HttpMethod.Put, Url + "/" + id, json));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        using var log = await client.GetAsync(Url + "/" + id + "/history");
        var entries = (await ReadJsonAsync(log)).GetProperty("items");
        Assert.Equal(2, entries.GetArrayLength());
        Assert.Contains("name", entries[0].GetProperty("changedFields").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("Example company", entries[0].GetProperty("before").GetProperty("name").GetString());
        Assert.Equal("Updated company", entries[0].GetProperty("after").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Concurrent_puts_with_same_version_only_one_succeeds()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        var client = ClientAs(SeedUser.SALES01);
        var requests = Enumerable.Range(1, 2).Select(i =>
        {
            var request = Json(HttpMethod.Put, Url + "/" + id, JsonSerializer.Serialize(new { name = "Edit " + i }));
            request.Headers.TryAddWithoutValidation("If-Match", "0");
            return request;
        }).ToArray();
        var responses = await Task.WhenAll(requests.Select(client.SendAsync));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM customer.history WHERE customer_id = @id", new { id }));
        foreach (var response in responses) response.Dispose();
        foreach (var request in requests) request.Dispose();
    }

    [Fact]
    public async Task Permissions_and_department_scope_apply_to_details_list_updates_and_overview()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        var foreign = ClientWith(TestJwtIssuer.BearerFor(Guid.NewGuid(), "customer-foreign-" + Guid.NewGuid().ToString("N"), "PC", "SALES_MANAGER"));
        foreach (var suffix in new[] { "", "/history", "/overview", "/contracts", "/price-lists", "/payment-sheets" })
        {
            using var response = await foreign.GetAsync(Url + "/" + id + suffix);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("CUS_NOT_FOUND", await ErrorCodeAsync(response));
        }
        using var list = await foreign.GetAsync(Url + "?q=" + customer.GetProperty("code").GetString());
        Assert.Equal(0, (await ReadJsonAsync(list)).GetProperty("total").GetInt64());
        using var change = Json(HttpMethod.Put, Url + "/" + id, """{"name":"Attack"}""");
        change.Headers.TryAddWithoutValidation("If-Match", "0");
        using var update = await foreign.SendAsync(change);
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        using var suspend = await foreign.SendAsync(Json(HttpMethod.Post, Url + "/" + id + "/suspend",
            """{"reason":"Not your customer"}""", Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.NotFound, suspend.StatusCode);
        using var anonymous = await Anonymous.GetAsync(Url + "/" + id);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var admin = await ClientAs(SeedUser.ADMIN).GetAsync(Url + "/" + id);
        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
        foreach (var user in new[] { SeedUser.DIRECTOR, SeedUser.ACC01, SeedUser.LEGAL01, SeedUser.OPS01 })
        {
            using var response = await ClientAs(user).GetAsync(Url + "/" + id);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using var denied = await ClientAs(SeedUser.SALES01).SendAsync(Json(HttpMethod.Post, Url + "/" + id + "/suspend",
            """{"reason":"Pending reconciliation"}""", Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Suspension_and_reactivation_are_audited_idempotent_and_preserve_active_contracts()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        var contractId = await AddContractAsync(id, "ACTIVE");
        var manager = ClientAs(SeedUser.SALESMGR);
        var path = Url + "/" + id + "/suspend";
        var key = Guid.NewGuid().ToString();
        var body = """{"reason":"Pending reconciliation"}""";
        using var suspend = await manager.SendAsync(Json(HttpMethod.Post, path, body, key));
        Assert.Equal(HttpStatusCode.OK, suspend.StatusCode);
        Assert.Equal("SUSPENDED", (await ReadJsonAsync(suspend)).GetProperty("status").GetString());
        using var replay = await manager.SendAsync(Json(HttpMethod.Post, path, body, key));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var again = await manager.SendAsync(Json(HttpMethod.Post, path, body, Guid.NewGuid().ToString()));
        Assert.Equal("CUS_INVALID_STATE", await ErrorCodeAsync(again));
        Assert.Equal("ACTIVE", await ScalarAsync<string>("SELECT status FROM contract.contract WHERE id = @contractId", new { contractId }));

        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        {
            var query = scope.ServiceProvider.GetRequiredService<ICustomerQuery>();
            Assert.False(await query.IsActiveAsync(id));
            Assert.True(await query.ExistsAsync(id));
            Assert.Equal(2, (await query.GetSummariesAsync([id, id, Guid.Parse("0192f0b0-0000-7000-8000-000000000001")])).Count);
            var tx = scope.ServiceProvider.GetRequiredService<ITransactionRunner>();
            var guard = scope.ServiceProvider.GetRequiredService<ContractCustomerGuard>();
            var exception = await Assert.ThrowsAsync<DomainException>(() => tx.ExecuteAsync(token => guard.EnsureCanCreateOrSubmitAsync(id, token)));
            Assert.Equal("CTR_CUSTOMER_NOT_ACTIVE", exception.Code.Code);
        }

        using var reactivate = await manager.SendAsync(Json(HttpMethod.Post, Url + "/" + id + "/reactivate",
            """{"reason":"Resolved"}""", Guid.NewGuid().ToString()));
        Assert.Equal("ACTIVE", (await ReadJsonAsync(reactivate)).GetProperty("status").GetString());
        Assert.Equal(3, await CountAsync("SELECT count(*) FROM customer.history WHERE customer_id = @id", new { id }));
        var mutation = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            "UPDATE customer.history SET reason = 'tampered' WHERE customer_id = @id", new { id }));
        Assert.Equal("23514", mutation.SqlState);
        await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("DELETE FROM customer.history WHERE customer_id = @id", new { id }));
        using var delete = await manager.DeleteAsync(Url + "/" + id);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, delete.StatusCode);
    }

    [Fact]
    public async Task ReadAll_does_not_grant_cross_department_write_access()
    {
        var foreign = ClientWith(TestJwtIssuer.BearerFor(Guid.NewGuid(), "foreign-owner-" + Guid.NewGuid().ToString("N"), "PC", "SALES"));
        using var created = await foreign.SendAsync(Json(HttpMethod.Post, Url, Body(Tax()), Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await ReadJsonAsync(created)).GetProperty("id").GetGuid();
        var role = "CUS_READER_" + Guid.NewGuid().ToString("N");
        await ExecuteAsync("""
            INSERT INTO identity.role(code, name, permissions, data_scope, system)
            VALUES (@role, 'Customer scoped editor with global read', ARRAY['Customer.Read','Customer.ReadAll','Customer.Update'], 'DEPARTMENT', false)
            """, new { role });
        // Direct SQL seed bypasses RoleAdminService's normal cache invalidation.
        Fixture.App.Services.GetRequiredService<IRolePermissions>().EvictAll();
        var reader = ClientWith(TestJwtIssuer.BearerFor(Guid.NewGuid(), "global-reader-" + Guid.NewGuid().ToString("N"), "KD", role));
        using var detail = await reader.GetAsync(Url + "/" + id);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var edit = Json(HttpMethod.Put, Url + "/" + id, """{"name":"Unauthorized edit"}""");
        edit.Headers.TryAddWithoutValidation("If-Match", "0");
        using var denied = await reader.SendAsync(edit);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [Theory]
    [InlineData("bad", "CUS_TAX_CODE_INVALID")]
    [InlineData("", "CUS_TAX_CODE_INVALID")]
    public async Task Invalid_tax_code_returns_422(string tax, string error)
    {
        using var response = await ClientAs(SeedUser.SALES01).SendAsync(Json(HttpMethod.Post, Url, Body(tax), Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(error, await ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Contract_guard_holds_customer_lock_until_contract_transaction_ends()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var transactions = scope.ServiceProvider.GetRequiredService<ITransactionRunner>();
        var guard = scope.ServiceProvider.GetRequiredService<ContractCustomerGuard>();
        var guarded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transaction = transactions.ExecuteAsync(async token =>
        {
            await guard.EnsureCanCreateOrSubmitAsync(id, token);
            guarded.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        });
        await guarded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            // Independent transaction must not update the locked row. A DB lock timeout proves the guard is effective.
            var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("""
                BEGIN;
                SET LOCAL lock_timeout = '100ms';
                UPDATE customer.customer SET status = 'SUSPENDED', status_reason = 'Concurrent suspension' WHERE id = @id;
                COMMIT;
                """, new { id }));
            Assert.Equal("55P03", error.SqlState);
        }
        finally { release.TrySetResult(); await transaction; }
        using var suspended = await ClientAs(SeedUser.SALESMGR).SendAsync(Json(HttpMethod.Post, Url + "/" + id + "/suspend",
            """{"reason":"Concurrent suspension"}""", Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.OK, suspended.StatusCode);
    }

    [Fact]
    public async Task Invalid_contact_rolls_back_customer_history_and_idempotency_key()
    {
        var client = ClientAs(SeedUser.SALES01);
        var tax = Tax();
        var key = Guid.NewGuid().ToString();
        var body = JsonSerializer.Serialize(new { name = "Example", taxCode = tax, contacts = new[] { new { name = "A", email = "bad", primary = true } } });
        using var invalid = await client.SendAsync(Json(HttpMethod.Post, Url, body, key));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM customer.customer WHERE tax_code = @tax", new { tax }));
        using var corrected = await client.SendAsync(Json(HttpMethod.Post, Url, Body(tax), key));
        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
        using var missingKey = await client.SendAsync(Json(HttpMethod.Post, Url, Body(Tax())));
        Assert.False(missingKey.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Search_filters_sort_and_tax_check_work_with_literal_wildcards()
    {
        var tax = Tax();
        var customer = await CreateAsync(tax);
        var client = ClientAs(SeedUser.SALES01);
        foreach (var q in new[] { tax, tax[..4] + " " + tax[4..], customer.GetProperty("code").GetString()! })
        {
            using var response = await client.GetAsync(Url + "?q=" + Uri.EscapeDataString(q) + "&status=ACTIVE&sort=name,asc&size=1");
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var list = await ReadJsonAsync(response);
            Assert.Equal(1, list.GetProperty("total").GetInt64());
            Assert.Equal(customer.GetProperty("id").GetGuid(), list.GetProperty("items")[0].GetProperty("id").GetGuid());
        }
        using var wildcard = await client.GetAsync(Url + "?q=%25unlikely-literal%25");
        Assert.Equal(0, (await ReadJsonAsync(wildcard)).GetProperty("total").GetInt64());
        using var punctuation = await client.GetAsync(Url + "?q=...");
        Assert.Equal(0, (await ReadJsonAsync(punctuation)).GetProperty("total").GetInt64());
        using var check = await client.GetAsync(Url + "/check-tax-code?taxCode=" + tax);
        Assert.True((await ReadJsonAsync(check)).GetProperty("exists").GetBoolean());
        using var badSort = await client.GetAsync(Url + "?sort=name,invalid");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badSort.StatusCode);
    }

    [Fact]
    public async Task Overview_reads_real_contract_pricing_and_billing_data()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        var contractId = await AddContractAsync(id, "ACTIVE");
        await AddContractAsync(id, "DRAFT");
        var priceId = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO pricing.price_list(id, code, scope, scope_id, service_type, name, list_version, currency, status,
                valid_from, owner_department_id)
            VALUES (@priceId, @code, 'CUSTOMER', @id, 'TEST', 'Customer price', 1, 'VND', 'EFFECTIVE', CURRENT_DATE - 1, @department)
            """, new { priceId, code = "BG-TEST-" + priceId, id, department = SeedUser.DEPT_KD });
        var oldPriceId = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO pricing.price_list(id, code, scope, scope_id, service_type, name, list_version, currency, status,
                valid_from, valid_to, owner_department_id)
            VALUES (@oldPriceId, @code, 'CONTRACT', @contractId, 'TEST', 'Previous contract price', 1, 'VND', 'EXPIRED',
                CURRENT_DATE - 60, CURRENT_DATE - 30, @department)
            """, new { oldPriceId, code = "BG-OLD-" + oldPriceId, contractId, department = SeedUser.DEPT_KD });
        var sheetId = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO billing.payment_sheet(id, number, kind, contract_id, customer_id, period_id, period_from, period_to,
                volume_lock_seq, currency, status, subtotal, tax_total, grand_total, created_by, updated_by)
            VALUES (@sheetId, @number, 'ORIGINAL', @contractId, @id, @periodId, CURRENT_DATE - 30, CURRENT_DATE - 1,
                1, 'VND', 'ISSUED', 1000000, 80000, 1080000, @actor, @actor)
            """, new { sheetId, number = "PS-CUS-" + sheetId.ToString("N")[..8], contractId, id, periodId = Guid.NewGuid(), actor = SeedUser.ACC01.Id });
        using var response = await ClientAs(SeedUser.SALES01).GetAsync(Url + "/" + id + "/overview");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var overview = await ReadJsonAsync(response);
        Assert.Equal(2, overview.GetProperty("contracts").GetProperty("total").GetInt64());
        Assert.Equal(1, overview.GetProperty("contracts").GetProperty("byStatus").GetProperty("ACTIVE").GetInt64());
        Assert.Equal(priceId, overview.GetProperty("priceLists").GetProperty("effective")[0].GetProperty("id").GetGuid());
        var paymentOverview = overview.GetProperty("paymentSheets");
        Assert.Equal(1, paymentOverview.GetProperty("total").GetInt64());
        Assert.Equal(1080000m, paymentOverview.GetProperty("outstandingTotal").GetProperty("amount").GetDecimal());
        Assert.Equal(sheetId, paymentOverview.GetProperty("latest")[0].GetProperty("id").GetGuid());
        Assert.DoesNotContain("paymentSheets: UNAVAILABLE", overview.GetProperty("warnings").EnumerateArray().Select(v => v.GetString()));
        using var prices = await ClientAs(SeedUser.SALES01).GetAsync(Url + "/" + id + "/price-lists");
        var priceHistory = await ReadJsonAsync(prices);
        Assert.Equal(2, priceHistory.GetProperty("total").GetInt64());
        Assert.Contains(priceHistory.GetProperty("items").EnumerateArray(), p => p.GetProperty("id").GetGuid() == oldPriceId);
        using var allScope = await ClientAs(SeedUser.DIRECTOR).GetAsync(Url + "/" + id + "/overview");
        var allOverview = await ReadJsonAsync(allScope);
        Assert.Equal(2, allOverview.GetProperty("contracts").GetProperty("total").GetInt64());
        Assert.Single(allOverview.GetProperty("priceLists").GetProperty("effective").EnumerateArray());
        Assert.Equal(1, allOverview.GetProperty("paymentSheets").GetProperty("total").GetInt64());
        using var payments = await ClientAs(SeedUser.SALES01).GetAsync(Url + "/" + id + "/payment-sheets");
        Assert.Equal(HttpStatusCode.OK, payments.StatusCode);
        var paymentPage = await ReadJsonAsync(payments);
        Assert.Equal(1, paymentPage.GetProperty("total").GetInt64());
        Assert.Equal(sheetId, paymentPage.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task History_endpoint_preserves_snapshots_paginates_and_enforces_scope()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        var sales = ClientAs(SeedUser.SALES01);
        using var edit = Json(HttpMethod.Put, $"{Url}/{id}", """{"name":"Updated customer","contacts":[]}""");
        edit.Headers.Add("If-Match", "\"0\"");
        Assert.Equal(HttpStatusCode.OK, (await sales.SendAsync(edit)).StatusCode);

        using var response = await sales.GetAsync($"{Url}/{id}/history?page=0&size=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await ReadJsonAsync(response);
        Assert.Equal(2, page.GetProperty("total").GetInt64());
        var change = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal("UPDATED", change.GetProperty("action").GetString());
        Assert.Equal("Example company", change.GetProperty("before").GetProperty("name").GetString());
        Assert.Equal("Updated customer", change.GetProperty("after").GetProperty("name").GetString());
        Assert.Equal(SeedUser.SALES01.Id, change.GetProperty("actorId").GetGuid());
        Assert.False(string.IsNullOrWhiteSpace(change.GetProperty("actorName").GetString()));
        using var older = await sales.GetAsync($"{Url}/{id}/history?page=1&size=1");
        Assert.Equal("CREATED", (await ReadJsonAsync(older)).GetProperty("items")[0].GetProperty("action").GetString());
        using var invalid = await sales.GetAsync($"{Url}/{id}/history?page=-1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        using var anonymous = await Anonymous.GetAsync($"{Url}/{id}/history");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        await ExecuteAsync("UPDATE customer.customer SET owner_department_id=@department WHERE id=@id",
            new { department = Guid.NewGuid(), id });
        using var outside = await sales.GetAsync($"{Url}/{id}/history");
        Assert.Equal("CUS_NOT_FOUND", await ErrorCodeAsync(outside));
    }

    [Fact]
    public async Task Failure_to_append_history_rolls_back_customer_and_outbox()
    {
        var customer = await CreateAsync(Tax());
        var id = customer.GetProperty("id").GetGuid();
        var publicationCount = await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @pattern",
            new { pattern = $"%{id}%" });
        // Only this disposable test database is changed. Reject precisely this customer's new history entry.
        await ExecuteAsync($$"""
            CREATE FUNCTION customer.test_reject_history_insert() RETURNS trigger LANGUAGE plpgsql AS $fn$
            BEGIN
              IF NEW.customer_id = '{{id:D}}'::uuid THEN RAISE EXCEPTION 'Test history storage failure'; END IF;
              RETURN NEW;
            END $fn$;
            CREATE TRIGGER test_reject_history_insert BEFORE INSERT ON customer.history
              FOR EACH ROW EXECUTE FUNCTION customer.test_reject_history_insert();
            """);
        try
        {
            using var edit = Json(HttpMethod.Put, $"{Url}/{id}", """{"name":"Must roll back","contacts":[]}""");
            edit.Headers.Add("If-Match", "\"0\"");
            using var response = await ClientAs(SeedUser.SALES01).SendAsync(edit);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("Example company", await ScalarAsync<string>("SELECT name FROM customer.customer WHERE id=@id", new { id }));
            Assert.Equal(0, await ScalarAsync<long>("SELECT version FROM customer.customer WHERE id=@id", new { id }));
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM customer.history WHERE customer_id=@id", new { id }));
            Assert.Equal(publicationCount, await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @pattern",
                new { pattern = $"%{id}%" }));
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER test_reject_history_insert ON customer.history; DROP FUNCTION customer.test_reject_history_insert();");
        }
    }

    [Fact]
    public async Task Customer_mutations_append_shared_audit_timeline_entries()
    {
        var created = await CreateAsync(Tax());
        var id = created.GetProperty("id").GetGuid();

        using var update = Json(HttpMethod.Put, $"{Url}/{id}",
            """{"name":"Updated company","address":"123 Le Loi","representative":{"fullName":"Representative","position":"Director"},"contacts":[{"name":"Contact","email":"contact@example.com","phone":"0903000111","primary":true}]}""");
        update.Headers.Add("If-Match", "\"0\"");
        using var updateResp = await ClientAs(SeedUser.SALES01).SendAsync(update);
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);

        using var suspend = Json(HttpMethod.Post, $"{Url}/{id}/suspend", """{"reason":"Tạm ngưng kiểm tra công nợ quá hạn"}""", Guid.NewGuid().ToString());
        using var suspendResp = await ClientAs(SeedUser.SALESMGR).SendAsync(suspend);
        Assert.Equal(HttpStatusCode.OK, suspendResp.StatusCode);

        using var reactivate = Json(HttpMethod.Post, $"{Url}/{id}/reactivate", """{"reason":"Khách hàng đã hoàn tất đối soát công nợ"}""", Guid.NewGuid().ToString());
        using var reactivateResp = await ClientAs(SeedUser.SALESMGR).SendAsync(reactivate);
        Assert.Equal(HttpStatusCode.OK, reactivateResp.StatusCode);

        var actions = await ListAsync<string>("""
            SELECT action FROM audit.audit_entry
            WHERE root_type = 'CUSTOMER' AND root_id = @id AND kind = 'BUSINESS'
            ORDER BY id
            """, new { id });
        Assert.Equal(["CUSTOMER_CREATED", "CUSTOMER_UPDATED", "CUSTOMER_SUSPENDED", "CUSTOMER_REACTIVATED"], actions);

        using var forbiddenResp = await ClientAs(SeedUser.SALES01).GetAsync($"/api/v1/audit/timeline?rootType=CUSTOMER&rootId={id}");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        using var timelineResp = await ClientAs(SeedUser.SALESMGR).GetAsync($"/api/v1/audit/timeline?rootType=CUSTOMER&rootId={id}");
        Assert.Equal(HttpStatusCode.OK, timelineResp.StatusCode);
        var timeline = await ReadJsonAsync(timelineResp);
        var timelineActions = timeline.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("action").GetString())
            .ToArray();
        Assert.Contains("CUSTOMER_CREATED", timelineActions);
        Assert.Contains("CUSTOMER_UPDATED", timelineActions);
        Assert.Contains("CUSTOMER_SUSPENDED", timelineActions);
        Assert.Contains("CUSTOMER_REACTIVATED", timelineActions);
    }

    private async Task<JsonElement> CreateAsync(string tax)
    {
        using var response = await ClientAs(SeedUser.SALES01).SendAsync(Json(HttpMethod.Post, Url, Body(tax), Guid.NewGuid().ToString()));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await ReadJsonAsync(response);
    }

    private static string Body(string tax) => JsonSerializer.Serialize(new { name = "Example company", taxCode = tax,
        representative = new { fullName = "Representative", position = "Director" },
        contacts = new[] { new { name = "Contact", email = "contact@example.com", phone = "0903000111", primary = true } } });

    private async Task<Guid> AddContractAsync(Guid customerId, string status)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO contract.contract (id, number, customer_id, title, effective_from, effective_to, value, payment_days,
                payment_method, status, requires_esign, owner_department_id, created_by, updated_by)
            VALUES (@id, @number, @customerId, 'Customer integration contract', CURRENT_DATE - 1, CURRENT_DATE + 25,
                100, 30, 'TRANSFER', @status, false, @department, @actor, @actor)
            """, new { id, number = "TEST-" + id, customerId, status, department = SeedUser.DEPT_KD, actor = SeedUser.SALES01.Id });
        return id;
    }
}
