using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using PortFlow.Identity.Infrastructure.Security;
using PortFlow.Pricing.Api;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Pricing;

public sealed class PricingSecurityAndAuditIT(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static string Iso(LocalDate date) => date.ToString("yyyy-MM-dd", null);

    private async Task<LocalDate> TodayAsync()
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        return scope.ServiceProvider.GetRequiredService<IBusinessClock>().Today();
    }

    private async Task<JsonElement> PostJsonAsync(HttpClient client, string path, object body, HttpStatusCode expected)
    {
        using var response = await client.SendAsync(
            Json(HttpMethod.Post, path, JsonSerializer.Serialize(body), Guid.NewGuid().ToString()));
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<(string Group, string Service)> CreateCatalogAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var group = "SEC_" + suffix;
        var service = "SVC_" + suffix;
        await PostJsonAsync(Http, "/api/v1/service-groups", new { code = group, name = group }, HttpStatusCode.Created);
        await PostJsonAsync(Http, "/api/v1/services", new
        {
            code = service,
            name = service,
            groupCode = group,
            uom = "SET",
            defaultTaxRate = 0.08m,
            mandatoryDefault = false,
        }, HttpStatusCode.Created);
        return (group, service);
    }

    private async Task<Guid> InsertCustomerAsync(Guid departmentId, string status = "ACTIVE")
    {
        var id = Guid.NewGuid();
        var suffix = id.ToString("N")[..8].ToUpperInvariant();
        var taxCode = Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString();
        await ExecuteAsync("""
            INSERT INTO customer.customer (
                id, code, name, tax_code, status, status_reason, owner_department_id, created_by, updated_by
            )
            VALUES (
                @id, @code, @name, @taxCode, @status, @reason, @departmentId, @actor, @actor
            )
            """, new
        {
            id,
            code = "KH-SEC-" + suffix,
            name = "Security IT Customer " + suffix,
            taxCode,
            status,
            reason = status == "SUSPENDED" ? "Suspended in test" : null,
            departmentId,
            actor = SeedUser.ADMIN.Id,
        });
        return id;
    }

    private async Task<Guid> InsertContractAsync(
        Guid customerId,
        Guid departmentId,
        LocalDate from,
        LocalDate to,
        string status = "ACTIVE")
    {
        var id = Guid.NewGuid();
        var suffix = id.ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync("""
            INSERT INTO contract.contract (
                id, number, customer_id, title, effective_from, effective_to,
                value, currency, payment_days, payment_method, status, requires_esign,
                cancel_reason, owner_department_id, created_by, updated_by
            )
            VALUES (
                @id, @number, @customerId, 'Security IT Contract', @from, @to,
                1000000, 'VND', 30, 'BANK_TRANSFER', @status, false,
                @cancelReason, @departmentId, @actor, @actor
            )
            """, new
        {
            id,
            number = "HD-SEC-" + suffix,
            customerId,
            from = from.ToDateOnly(),
            to = to.ToDateOnly(),
            status,
            cancelReason = status == "CANCELLED" ? "Cancelled in test" : null,
            departmentId,
            actor = SeedUser.ADMIN.Id,
        });
        return id;
    }

    private async Task<Guid> InsertPriceListWithLineAsync(
        string scope,
        Guid? scopeId,
        string group,
        string service,
        LocalDate from,
        LocalDate? to,
        string status,
        Guid departmentId,
        int listVersion = 1,
        Guid? previousVersionId = null)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO pricing.price_list (
                id, code, scope, scope_id, service_type, name, list_version,
                currency, status, valid_from, valid_to, previous_version_id, owner_department_id, created_by
            )
            VALUES (
                @id, @code, @scope, @scopeId, @group, 'Security IT list', @listVersion,
                'VND', @status, @from, @to, @previousVersionId, @departmentId, @actor
            );
            INSERT INTO pricing.price_list_line (id, price_list_id, service_code, unit_price, uom, min_qty)
            VALUES (@lineId, @id, @service, 123456, 'SET', 0);
            """, new
        {
            id,
            code = "BG-SEC-" + id.ToString("N")[..10].ToUpperInvariant(),
            scope,
            scopeId,
            group,
            service,
            listVersion,
            status,
            from = from.ToDateOnly(),
            to = to?.ToDateOnly(),
            previousVersionId,
            departmentId,
            actor = SeedUser.SALES01.Id,
            lineId = Guid.NewGuid(),
        });
        return id;
    }

    private async Task<SeedUser> CreateCustomUserAsync(string[] permissions, string dataScope, Guid? departmentId)
    {
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var role = "IT_ROLE_" + suffix.ToUpperInvariant();
        var user = new SeedUser("sec" + suffix, Guid.NewGuid(), "Security Reader", "sec@example.test",
            departmentId == SeedUser.DEPT_KD ? "KD" : departmentId == SeedUser.DEPT_PC ? "PC" : "", [role]);

        await ExecuteAsync("""
            INSERT INTO identity.role (code, name, permissions, data_scope, system)
            VALUES (@role, 'IT Custom Role', @permissions, @dataScope, false);
            INSERT INTO identity.app_user (id, username, full_name, email, department_id, active, sync_source)
            VALUES (@Id, @Username, @FullName, @Email, @departmentId, true, 'SEED');
            INSERT INTO identity.user_role (user_id, role_code) VALUES (@Id, @role);
            """, new { role, permissions, dataScope, user.Id, user.Username, user.FullName, user.Email, departmentId });

        Fixture.App.Services.GetRequiredService<IRolePermissions>().EvictAll();
        return user;
    }

    [Fact]
    public async Task F01_Resolve_rejects_foreign_department_and_missing_contract_and_allows_authorized()
    {
        var today = await TodayAsync();
        var catalog = await CreateCatalogAsync();
        var foreignCustomer = await InsertCustomerAsync(SeedUser.DEPT_PC);
        var foreignContract = await InsertContractAsync(foreignCustomer, SeedUser.DEPT_PC, today, today.PlusDays(30));
        await InsertPriceListWithLineAsync("CONTRACT", foreignContract, catalog.Group, catalog.Service,
            today, today.PlusDays(30), "EFFECTIVE", SeedUser.DEPT_PC);

        var sales = ClientAs(SeedUser.SALES01);
        using var forbidden = await sales.GetAsync(
            $"/api/v1/price-lists/resolve?contractId={foreignContract}&serviceCode={catalog.Service}&from={Iso(today)}&to={Iso(today)}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var missing = await sales.GetAsync(
            $"/api/v1/price-lists/resolve?contractId={Guid.NewGuid()}&serviceCode={catalog.Service}&from={Iso(today)}&to={Iso(today)}");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        // ALL-scope user (ACCOUNTANT) can still resolve the contract.
        using var allowedAll = await ClientAs(SeedUser.ACC01).GetAsync(
            $"/api/v1/price-lists/resolve?contractId={foreignContract}&serviceCode={catalog.Service}&from={Iso(today)}&to={Iso(today)}");
        Assert.Equal(HttpStatusCode.OK, allowedAll.StatusCode);
        var body = await ReadJsonAsync(allowedAll);
        Assert.Equal(123456m, Assert.Single(body.GetProperty("segments").EnumerateArray()).GetProperty("unitPrice").GetDecimal());
    }

    [Fact]
    public async Task OverlapCheck_rejects_foreign_department_and_missing_targets_without_excludeId()
    {
        var today = await TodayAsync();
        var foreignCustomer = await InsertCustomerAsync(SeedUser.DEPT_PC);
        var foreignContract = await InsertContractAsync(foreignCustomer, SeedUser.DEPT_PC, today, today.PlusDays(30));
        var sales = ClientAs(SeedUser.SALES01);

        using var foreignContractRes = await sales.GetAsync(
            $"/api/v1/price-lists/overlap-check?scope=CONTRACT&scopeId={foreignContract}&serviceType=CONT_HANDLING&validFrom={Iso(today)}");
        Assert.Equal(HttpStatusCode.Forbidden, foreignContractRes.StatusCode);

        using var foreignCustomerRes = await sales.GetAsync(
            $"/api/v1/price-lists/overlap-check?scope=CUSTOMER&scopeId={foreignCustomer}&serviceType=CONT_HANDLING&validFrom={Iso(today)}");
        Assert.Equal(HttpStatusCode.Forbidden, foreignCustomerRes.StatusCode);

        using var missingRes = await sales.GetAsync(
            $"/api/v1/price-lists/overlap-check?scope=CONTRACT&scopeId={Guid.NewGuid()}&serviceType=CONT_HANDLING&validFrom={Iso(today)}");
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
    }

    [Theory]
    [InlineData("CONTRACT")]
    [InlineData("CUSTOMER")]
    public async Task F02_Create_rejects_nonexistent_target_with_422(string scope)
    {
        var today = await TodayAsync();
        var body = await PostJsonAsync(ClientAs(SeedUser.SALES01), "/api/v1/price-lists", new
        {
            scope,
            scopeId = Guid.NewGuid(),
            serviceType = "CONT_HANDLING",
            name = "Invalid target",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(10)),
            lines = Array.Empty<object>(),
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("PRC_SCOPE_TARGET_INVALID", body.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task F02_Create_and_Submit_validate_department_status_date_window_and_owner_department()
    {
        var today = await TodayAsync();
        var catalog = await CreateCatalogAsync();
        var sales = ClientAs(SeedUser.SALES01);

        var foreignCustomer = await InsertCustomerAsync(SeedUser.DEPT_PC);
        var foreignContract = await InsertContractAsync(foreignCustomer, SeedUser.DEPT_PC, today, today.PlusDays(30));

        await PostJsonAsync(sales, "/api/v1/price-lists", new
        {
            scope = "CONTRACT",
            scopeId = foreignContract,
            serviceType = catalog.Group,
            name = "Foreign contract",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(10)),
            lines = Array.Empty<object>(),
        }, HttpStatusCode.Forbidden);

        await PostJsonAsync(sales, "/api/v1/price-lists", new
        {
            scope = "CUSTOMER",
            scopeId = foreignCustomer,
            serviceType = catalog.Group,
            name = "Foreign customer",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(10)),
            lines = Array.Empty<object>(),
        }, HttpStatusCode.Forbidden);

        var kdCustomer = await InsertCustomerAsync(SeedUser.DEPT_KD);
        var kdContract = await InsertContractAsync(kdCustomer, SeedUser.DEPT_KD, today, today.PlusDays(20));

        // Dates outside contract validity are rejected with 422.
        var outOfWindow = await PostJsonAsync(sales, "/api/v1/price-lists", new
        {
            scope = "CONTRACT",
            scopeId = kdContract,
            serviceType = catalog.Group,
            name = "Outside window",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(25)),
            lines = Array.Empty<object>(),
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("PRC_SCOPE_TARGET_INVALID", outOfWindow.GetProperty("errorCode").GetString());

        // Cancelled contract is rejected.
        var cancelledContract = await InsertContractAsync(kdCustomer, SeedUser.DEPT_KD, today, today.PlusDays(20), "CANCELLED");
        var cancelledRes = await PostJsonAsync(sales, "/api/v1/price-lists", new
        {
            scope = "CONTRACT",
            scopeId = cancelledContract,
            serviceType = catalog.Group,
            name = "Cancelled contract",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(10)),
            lines = Array.Empty<object>(),
        }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("PRC_SCOPE_TARGET_INVALID", cancelledRes.GetProperty("errorCode").GetString());

        // Valid creation assigns owner_department_id from the target, even when created by ALL-scope role in another dept.
        var allCreator = await CreateCustomUserAsync(["PriceList.Read", "PriceList.Create", "PriceList.Submit"], "ALL", SeedUser.DEPT_PC);
        var created = await PostJsonAsync(ClientAs(allCreator), "/api/v1/price-lists", new
        {
            scope = "CUSTOMER",
            scopeId = kdCustomer,
            serviceType = catalog.Group,
            name = "Valid customer list",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(10)),
            lines = new[] { new { serviceCode = catalog.Service, unitPrice = 50000m, uom = "SET", minQty = 0m } },
        }, HttpStatusCode.Created);
        Assert.Equal(SeedUser.DEPT_KD, created.GetProperty("ownerDepartmentId").GetGuid());
        var listId = created.GetProperty("id").GetGuid();

        // Suspend customer before submit → Submit revalidates target and rejects with 422.
        await ExecuteAsync(
            "UPDATE customer.customer SET status = 'SUSPENDED', status_reason = 'Test suspend' WHERE id = @kdCustomer",
            new { kdCustomer });
        var submitDenied = await PostJsonAsync(sales, $"/api/v1/price-lists/{listId}/submit", new { }, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("PRC_SCOPE_TARGET_INVALID", submitDenied.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task F03_Standard_draft_visibility_is_consistent_and_keeps_director_approval_working()
    {
        var today = await TodayAsync();
        var catalog = await CreateCatalogAsync();
        var sales = ClientAs(SeedUser.SALES01);
        var created = await PostJsonAsync(sales, "/api/v1/price-lists", new
        {
            scope = "GLOBAL",
            scopeId = (Guid?)null,
            serviceType = "*",
            name = "Standard draft F03",
            currency = "VND",
            validFrom = "2025-01-01",
            validTo = "2025-01-10",
            lines = new[] { new { serviceCode = catalog.Service, unitPrice = 99000m, uom = "SET", minQty = 0m } },
        }, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();

        var foreignReader = await CreateCustomUserAsync(["PriceList.Read"], "DEPARTMENT", SeedUser.DEPT_PC);
        var foreignClient = ClientAs(foreignReader);
        var directorClient = ClientAs(SeedUser.DIRECTOR);

        // Foreign department reader cannot see GLOBAL draft in list or direct detail/history/versions.
        using (var list = await foreignClient.GetAsync("/api/v1/price-lists?scope=GLOBAL&size=100"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var page = await ReadJsonAsync(list);
            Assert.DoesNotContain(page.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetGuid() == id);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await foreignClient.GetAsync($"/api/v1/price-lists/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await foreignClient.GetAsync($"/api/v1/price-lists/{id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await foreignClient.GetAsync($"/api/v1/price-lists/{id}/versions")).StatusCode);

        // DIRECTOR (ALL-scope, no Pricing.ManageStandard) cannot read unsubmitted DRAFT.
        Assert.Equal(HttpStatusCode.Forbidden, (await directorClient.GetAsync($"/api/v1/price-lists/{id}")).StatusCode);

        // Once SUBMITTED, DIRECTOR can see it in list and read detail for approval, while foreign DEPARTMENT reader stays blocked.
        await PostJsonAsync(sales, $"/api/v1/price-lists/{id}/submit", new { }, HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await directorClient.GetAsync($"/api/v1/price-lists/{id}")).StatusCode);
        using (var list = await directorClient.GetAsync("/api/v1/price-lists?scope=GLOBAL&size=100"))
        {
            var page = await ReadJsonAsync(list);
            Assert.Contains(page.GetProperty("items").EnumerateArray(), row => row.GetProperty("id").GetGuid() == id);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await foreignClient.GetAsync($"/api/v1/price-lists/{id}")).StatusCode);

        // DEPARTMENT-scoped user without a department_id fails closed on department-owned price lists.
        var kdCustomer = await InsertCustomerAsync(SeedUser.DEPT_KD);
        var kdList = await InsertPriceListWithLineAsync("CUSTOMER", kdCustomer, catalog.Group, catalog.Service,
            today, today.PlusDays(5), "EFFECTIVE", SeedUser.DEPT_KD);
        var noDeptReader = await CreateCustomUserAsync(["PriceList.Read"], "DEPARTMENT", null);
        Assert.Equal(HttpStatusCode.Forbidden, (await ClientAs(noDeptReader).GetAsync($"/api/v1/price-lists/{kdList}")).StatusCode);
    }

    [Fact]
    public async Task F03_Versions_filters_out_unpublished_standard_draft_for_unauthorized_reader()
    {
        var today = await TodayAsync();
        var catalog = await CreateCatalogAsync();
        var groupId = await ScalarAsync<Guid>("SELECT id FROM pricing.service_group WHERE code = @code", new { code = catalog.Group });

        var v1 = await InsertPriceListWithLineAsync("SERVICE_GROUP", groupId, catalog.Group, catalog.Service,
            today, today.PlusDays(30), "EFFECTIVE", SeedUser.DEPT_KD, listVersion: 1);
        var v2 = await InsertPriceListWithLineAsync("SERVICE_GROUP", groupId, catalog.Group, catalog.Service,
            today.PlusDays(10), today.PlusDays(30), "DRAFT", SeedUser.DEPT_KD, listVersion: 2, previousVersionId: v1);

        var foreignReader = await CreateCustomUserAsync(["PriceList.Read"], "DEPARTMENT", SeedUser.DEPT_PC);
        using var versionsRes = await ClientAs(foreignReader).GetAsync($"/api/v1/price-lists/{v1}/versions");
        Assert.Equal(HttpStatusCode.OK, versionsRes.StatusCode);
        var versions = (await ReadJsonAsync(versionsRes)).EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(v1, versions);
        Assert.DoesNotContain(v2, versions);
    }

    [Fact]
    public async Task F04_UpdateHeader_allows_currency_change_on_v1_draft_and_blocks_v2_draft()
    {
        var today = await TodayAsync();
        var catalog = await CreateCatalogAsync();
        var customer = await InsertCustomerAsync(SeedUser.DEPT_KD);
        var sales = ClientAs(SeedUser.SALES01);

        // v1 draft: changing VND -> USD succeeds and persists.
        var created = await PostJsonAsync(sales, "/api/v1/price-lists", new
        {
            scope = "CUSTOMER",
            scopeId = customer,
            serviceType = catalog.Group,
            name = "Currency v1",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(30)),
            lines = Array.Empty<object>(),
        }, HttpStatusCode.Created);
        var v1Id = created.GetProperty("id").GetGuid();

        using var updateV1 = Json(HttpMethod.Put, $"/api/v1/price-lists/{v1Id}", JsonSerializer.Serialize(new
        {
            scope = "CUSTOMER",
            scopeId = customer,
            serviceType = catalog.Group,
            name = "Currency v1 USD",
            currency = "USD",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(30)),
        }));
        updateV1.Headers.TryAddWithoutValidation("If-Match", created.GetProperty("version").GetInt64().ToString());
        using var updateV1Res = await sales.SendAsync(updateV1);
        Assert.Equal(HttpStatusCode.OK, updateV1Res.StatusCode);
        var updatedV1 = await ReadJsonAsync(updateV1Res);
        Assert.Equal("USD", updatedV1.GetProperty("currency").GetString());

        // v2 draft with previous_version_id: currency change is rejected with 422 PRC_SCOPE_INVALID.
        var baseCustomer = await InsertCustomerAsync(SeedUser.DEPT_KD);
        var baseId = await InsertPriceListWithLineAsync("CUSTOMER", baseCustomer, catalog.Group, catalog.Service,
            today, today.PlusDays(30), "EFFECTIVE", SeedUser.DEPT_KD, listVersion: 1);
        var v2 = await PostJsonAsync(sales, $"/api/v1/price-lists/{baseId}/new-version", new
        {
            validFrom = Iso(today.PlusDays(5)),
            copyLines = true,
        }, HttpStatusCode.Created);
        var v2Id = v2.GetProperty("id").GetGuid();

        using var updateV2 = Json(HttpMethod.Put, $"/api/v1/price-lists/{v2Id}", JsonSerializer.Serialize(new
        {
            scope = "CUSTOMER",
            scopeId = baseCustomer,
            serviceType = catalog.Group,
            name = "Currency v2 USD",
            currency = "USD",
            validFrom = Iso(today.PlusDays(5)),
            validTo = Iso(today.PlusDays(30)),
        }));
        updateV2.Headers.TryAddWithoutValidation("If-Match", v2.GetProperty("version").GetInt64().ToString());
        using var updateV2Res = await sales.SendAsync(updateV2);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, updateV2Res.StatusCode);
        Assert.Equal("PRC_SCOPE_INVALID", await ErrorCodeAsync(updateV2Res));
    }

    [Fact]
    public async Task G02_Shared_audit_records_cancel_revise_billing_used_and_catalog_crud()
    {
        var today = await TodayAsync();
        var (group, service) = await CreateCatalogAsync();
        var groupId = await ScalarAsync<Guid>("SELECT id FROM pricing.service_group WHERE code = @group", new { group });
        var serviceId = await ScalarAsync<Guid>("SELECT id FROM pricing.service WHERE code = @service", new { service });

        // Update + Deactivate service -> shared audit entries exist.
        using (var putSvc = Json(HttpMethod.Put, $"/api/v1/services/{serviceId}", JsonSerializer.Serialize(new
        {
            code = service,
            name = "Updated Audit Service",
            groupCode = group,
            uom = "SET",
            defaultTaxRate = 0.1m,
            mandatoryDefault = false,
        })))
        {
            using var putRes = await Http.SendAsync(putSvc);
            Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        }

        await PostJsonAsync(Http, $"/api/v1/services/{serviceId}/deactivate", new { }, HttpStatusCode.OK);

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE entity_id = @groupId AND action = 'SERVICE_GROUP_CREATED'", new { groupId }));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE entity_id = @serviceId AND action = 'SERVICE_CREATED'", new { serviceId }));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE entity_id = @serviceId AND action = 'SERVICE_UPDATED'", new { serviceId }));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE entity_id = @serviceId AND action = 'SERVICE_DEACTIVATED'", new { serviceId }));

        // Cancel & Revise price list -> shared audit entries exist.
        var customer = await InsertCustomerAsync(SeedUser.DEPT_KD);
        var sales = ClientAs(SeedUser.SALES01);
        var toCancel = await PostJsonAsync(sales, "/api/v1/price-lists", new
        {
            scope = "CUSTOMER",
            scopeId = customer,
            serviceType = "CONT_HANDLING",
            name = "Audit cancel",
            currency = "VND",
            validFrom = Iso(today),
            validTo = Iso(today.PlusDays(10)),
            lines = Array.Empty<object>(),
        }, HttpStatusCode.Created);
        var cancelId = toCancel.GetProperty("id").GetGuid();
        await PostJsonAsync(sales, $"/api/v1/price-lists/{cancelId}/cancel", new { reason = "No longer needed" }, HttpStatusCode.OK);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE root_id = @cancelId AND action = 'PRICE_LIST_CANCELLED'", new { cancelId }));

        var toReviseId = await InsertPriceListWithLineAsync("CUSTOMER", customer, "CONT_HANDLING", "CONT20_HANDLING",
            today.PlusDays(20), today.PlusDays(30), "REJECTED", SeedUser.DEPT_KD, listVersion: 2);
        await PostJsonAsync(sales, $"/api/v1/price-lists/{toReviseId}/revise", new { }, HttpStatusCode.OK);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE root_id = @toReviseId AND action = 'PRICE_LIST_REVISED'", new { toReviseId }));

        // MarkUsedAsync -> shared audit entry PRICE_LIST_BILLING_USED exists.
        var effectiveId = await InsertPriceListWithLineAsync("CUSTOMER", customer, "CONT_HANDLING", "CONT20_HANDLING",
            today.PlusDays(40), today.PlusDays(60), "EFFECTIVE", SeedUser.DEPT_KD, listVersion: 3);
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IPricingResolver>()
                .MarkUsedAsync(effectiveId, today.PlusDays(45));
        }
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE root_id = @effectiveId AND action = 'PRICE_LIST_BILLING_USED'", new { effectiveId }));
    }
}
