using PortFlow.Billing;
using PortFlow.Shared.Domain;
using System.Net;
using System.Text.Json;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using PortFlow.ESign.Api;
using PortFlow.ESign.Application;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;

namespace PortFlow.Tests.Billing;

public sealed class BillingCalculationTests
{
    [Fact]
    public void CalculatesEachLineAndSumsAmountsAndTax()
    {
        var (firstAuto, firstAmount, firstTax) = BillingMath.Calculate(10m, 650000m, 0m, 0.08m);
        var (secondAuto, secondAmount, secondTax) = BillingMath.Calculate(30m, 110000m, 0m, 0.08m);

        Assert.Equal((6500000m, 6500000m, 520000m), (firstAuto, firstAmount, firstTax));
        Assert.Equal((3300000m, 3300000m, 264000m), (secondAuto, secondAmount, secondTax));
        Assert.Equal((9800000m, 784000m, 10584000m), BillingMath.Totals([
            new LineRow { Amount = firstAmount, TaxAmount = firstTax },
            new LineRow { Amount = secondAmount, TaxAmount = secondTax }
        ]));
    }

    [Fact]
    public void RoundsMoneyAwayFromZeroAfterMultiplication()
    {
        var (auto, amount, tax) = BillingMath.Calculate(0.333m, 100.05m, 0m, 0.08m);
        Assert.Equal((33.32m, 33.32m, 2.67m), (auto, amount, tax));
    }

    [Theory]
    [InlineData(-1, 100, 0)]
    [InlineData(1, -100, 0)]
    [InlineData(1, 100, -0.01)]
    [InlineData(1.0001, 100, 0)]
    public void RejectsInvalidInput(decimal quantity, decimal price, decimal taxRate)
    {
        var error = Assert.Throws<DomainException>(() => BillingMath.Calculate(quantity, price, 0m, taxRate));
        Assert.Equal(BillingError.InvalidInput, error.Code);
    }
}

public sealed class BillingIntegrationFixture : IntegrationFixture
{
    internal static readonly byte[] SignedPdf = "%PDF-1.4\nsigned billing integration test"u8.ToArray();
    protected override Dictionary<string, string?> Settings()
    {
        var settings = base.Settings();
        settings["Portflow:ESign:Enabled"] = "true";
        settings["Portflow:ESign:DocumentTypes:0"] = "PAYMENT_SHEET";
        return settings;
    }
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        // Program's feature flag is evaluated before WebApplicationFactory's configuration callback.
        // Register F08 explicitly in this fixture using the same production module registration.
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration, Settings());
        builder.Services.Clear();
        foreach (var existing in services) builder.Services.Add(existing);
        var initial = builder.Services.Count;
        PortFlow.ESign.ESignModule.AddPortFlowESign(builder);
        foreach (var descriptor in builder.Services.Skip(initial)) services.Add(descriptor);
        var provider = Substitute.For<IESignProvider>();
        provider.DownloadAsync(Arg.Any<SignedDocument>(), Arg.Any<CancellationToken>()).Returns(SignedPdf);
        services.RemoveAll<IESignProvider>(); services.AddSingleton(provider);
    }
}
[CollectionDefinition("billing-integration")]
public sealed class BillingIntegrationCollection : ICollectionFixture<BillingIntegrationFixture> { }

[Collection("billing-integration")]
public sealed class BillingInputIntegrationTests(BillingIntegrationFixture fixture) : IntegrationTest(fixture)
{
    private static readonly Guid Customer = Guid.Parse("0192f0b0-0000-7000-8000-000000000001");
    private async Task<JsonElement> Post(SeedUser user, string path, object body, HttpStatusCode expected = HttpStatusCode.OK, string? key = null)
    {
        using var client = ClientAs(user);
        using var result = await client.SendAsync(Json(HttpMethod.Post, path, JsonSerializer.Serialize(body), key ?? Guid.NewGuid().ToString()));
        var text = await result.Content.ReadAsStringAsync();
        Assert.True(result.StatusCode == expected, $"{path}: {result.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement;
    }

    private async Task<(Guid Contract, Guid Period)> Input(bool locked = true, bool split = false, bool zero = false)
    {
        var contract = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO contract.contract(id,number,customer_id,title,effective_from,effective_to,value,currency,
                payment_days,payment_method,status,requires_esign,signing_state,owner_department_id,created_by,updated_by,
                approved_at,activated_at)
            SELECT @id, @number, customer_id,title,effective_from,effective_to,value,currency,
                payment_days,payment_method,status,requires_esign,signing_state,owner_department_id,created_by,updated_by,
                approved_at,activated_at
            FROM contract.contract WHERE number='HD-DEMO-F07-2026';
            INSERT INTO contract.contract_terms(id,contract_id,valid_from,effective_to,payment_days,payment_method,apply_sequence)
            VALUES(gen_random_uuid(),@id,'2026-01-01','2026-12-31',30,'BANK_TRANSFER',0);
            INSERT INTO contract.contract_active_period(id,contract_id,valid_from,valid_to,reason,recorded_at)
            SELECT gen_random_uuid(),id,effective_from,effective_to,'ACTIVATION',activated_at FROM contract.contract WHERE id=@id;
            INSERT INTO contract.contract_service(id,contract_id,service_code,mandatory,valid_from)
            VALUES(gen_random_uuid(),@id,'CONT20_HANDLING',true,'2026-01-01');
            """, new { id = contract, number = "BILLING-IT-" + contract.ToString("N") });
        if (split)
            await ExecuteAsync("""
                INSERT INTO pricing.price_list(id,code,scope,scope_id,service_type,name,list_version,currency,status,valid_from,valid_to)
                SELECT @price,@code,'CONTRACT',@contract,g.code,'Billing scoped price',1,'VND','EFFECTIVE','2026-03-16','2026-03-31'
                FROM pricing.service s JOIN pricing.service_group g ON g.id=s.group_id WHERE s.code='CONT20_HANDLING';
                INSERT INTO pricing.price_list_line(id,price_list_id,service_code,unit_price,uom,min_qty)
                VALUES(gen_random_uuid(),@price,'CONT20_HANDLING',700000,'CONT20',5);
                """, new { price = Guid.NewGuid(), contract, code = "BILLING-PRICE-" + contract.ToString("N") });
        var period = await Post(SeedUser.OPS01, "/api/v1/volume-periods", new
        {
            contractId = contract, customerId = Customer, periodFrom = "2026-03-01", periodTo = "2026-03-31"
        });
        var id = period.GetProperty("id").GetGuid();
        if (!zero)
            await Post(SeedUser.OPS01, $"/api/v1/volume-periods/{id}/records:batch", new[]
            {
                new { serviceCode = "CONT20_HANDLING", occurredOn = "2026-03-05", quantity = 2, uom = "CONT20", status = "PENDING_RECONCILE" },
                new { serviceCode = "CONT20_HANDLING", occurredOn = "2026-03-20", quantity = 3, uom = "CONT20", status = "PENDING_RECONCILE" }
            });
        if (locked)
        {
            await Post(SeedUser.OPS01, $"/api/v1/volume-periods/{id}/records:confirm", new { all = true });
            await Post(SeedUser.OPSLEAD, $"/api/v1/volume-periods/{id}/lock", new { });
        }
        return (contract, id);
    }

    private async Task<JsonElement> Options(Guid contract, Guid period)
    {
        using var client = ClientAs(SeedUser.ACC01);
        var response = await client.GetAsync($"/api/v1/payment-sheets/create-options?contractId={contract}&periodId={period}");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private static object Request(Guid contract, Guid period, JsonElement options, int lockSeq = 1, bool forge = false)
    {
        var prices = options.GetProperty("services").EnumerateArray().ToArray();
        return new
        {
            contractId = contract, periodId = period, periodFrom = "2026-03-01", periodTo = "2026-03-31", volumeLockSeq = lockSeq,
            lines = options.GetProperty("volumes").EnumerateArray().Select(v => new
            {
                serviceCode = v.GetProperty("serviceCode").GetString(), from = v.GetProperty("segmentFrom").GetString(),
                to = v.GetProperty("segmentTo").GetString(), quantity = v.GetProperty("quantity").GetDecimal() + (forge ? 1 : 0),
                priceListId = prices.Single(p => p.GetProperty("code").GetString() == v.GetProperty("serviceCode").GetString() &&
                    p.GetProperty("segmentFrom").GetString() == v.GetProperty("segmentFrom").GetString()).GetProperty("priceListId").GetGuid()
            }).ToArray()
        };
    }

    [Fact]
    public async Task CreatesFromRealLockedVolumeWithSnapshotsAndIdempotentReplay()
    {
        var (contract, period) = await Input();
        var options = await Options(contract, period);
        var body = Request(contract, period, options);
        var key = Guid.NewGuid().ToString();
        var created = await Post(SeedUser.ACC01, "/api/v1/payment-sheets", body, HttpStatusCode.Created, key);
        var replay = await Post(SeedUser.ACC01, "/api/v1/payment-sheets", body, HttpStatusCode.Created, key);
        var id = created.GetProperty("sheet").GetProperty("id").GetGuid();
        Assert.Equal(id, replay.GetProperty("sheet").GetProperty("id").GetGuid());
        Assert.Equal(3510000m, created.GetProperty("sheet").GetProperty("grandTotal").GetDecimal());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM pricing.price_usage WHERE id=@id", new { id }));
        await Post(SeedUser.ACC01, "/api/v1/payment-sheets", body, HttpStatusCode.UnprocessableEntity);
        using var client = ClientAs(SeedUser.ACC01);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/payment-sheets/{id}")).StatusCode);
        var refreshed = await Options(contract, period);
        Assert.DoesNotContain(refreshed.GetProperty("periods").EnumerateArray(), p => p.GetProperty("id").GetGuid() == period);
    }

    [Fact]
    public async Task SplitsMidPeriodPricesUsesScopePriorityAndMinimumQuantity()
    {
        var (contract, period) = await Input(split: true);
        var options = await Options(contract, period);
        Assert.Equal(2, options.GetProperty("volumes").GetArrayLength());
        var created = await Post(SeedUser.ACC01, "/api/v1/payment-sheets", Request(contract, period, options), HttpStatusCode.Created);
        var lines = created.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(2m, lines[0].GetProperty("actualQuantity").GetDecimal());
        Assert.Equal(650000m, lines[0].GetProperty("unitPriceSnapshot").GetDecimal());
        Assert.Equal(3m, lines[1].GetProperty("actualQuantity").GetDecimal());
        Assert.Equal(5m, lines[1].GetProperty("billedQuantity").GetDecimal());
        Assert.Equal(700000m, lines[1].GetProperty("unitPriceSnapshot").GetDecimal());
        Assert.Equal(5184000m, created.GetProperty("sheet").GetProperty("grandTotal").GetDecimal());
    }

    [Fact]
    public async Task HistoricalBillingSkipsTheGapBetweenVerifiedActivePeriods()
    {
        var (contract, period) = await Input(locked: false, zero: true);
        await ExecuteAsync("""
            UPDATE contract.contract_active_period SET valid_to='2026-03-10' WHERE contract_id=@contract;
            INSERT INTO contract.contract_active_period(id,contract_id,valid_from,valid_to,reason,recorded_at)
            VALUES(gen_random_uuid(),@contract,'2026-03-20','2026-12-31','EXTENSION',now());
            UPDATE contract.contract SET status='EXPIRED' WHERE id=@contract;
            """, new { contract });
        var recordsUrl = $"/api/v1/volume-periods/{period}/records:batch";
        await Post(SeedUser.OPS01, recordsUrl, new[]
        {
            new { serviceCode = "CONT20_HANDLING", occurredOn = "2026-03-15", quantity = 2, uom = "CONT20", status = "PENDING_RECONCILE" }
        }, HttpStatusCode.UnprocessableEntity);
        await Post(SeedUser.OPS01, recordsUrl, new[]
        {
            new { serviceCode = "CONT20_HANDLING", occurredOn = "2026-03-05", quantity = 2, uom = "CONT20", status = "PENDING_RECONCILE" },
            new { serviceCode = "CONT20_HANDLING", occurredOn = "2026-03-20", quantity = 3, uom = "CONT20", status = "PENDING_RECONCILE" }
        });
        await Post(SeedUser.OPS01, $"/api/v1/volume-periods/{period}/records:confirm", new { all = true });
        await Post(SeedUser.OPSLEAD, $"/api/v1/volume-periods/{period}/lock", new { });

        var options = await Options(contract, period);
        Assert.Contains(options.GetProperty("contracts").EnumerateArray(), c => c.GetProperty("id").GetGuid() == contract);
        Assert.Contains(options.GetProperty("periods").EnumerateArray(), p => p.GetProperty("id").GetGuid() == period);
        var created = await Post(SeedUser.ACC01, "/api/v1/payment-sheets", Request(contract, period, options), HttpStatusCode.Created);
        var lines = created.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal("2026-03-10", lines[0].GetProperty("segmentTo").GetString());
        Assert.Equal("2026-03-20", lines[1].GetProperty("segmentFrom").GetString());
    }

    [Fact]
    public async Task PriceAddendumWithoutPricingEvidenceBlocksPreviewAndSubmit()
    {
        var (contract, period) = await Input();
        var created = await Post(SeedUser.ACC01, "/api/v1/payment-sheets", Request(contract, period, await Options(contract, period)), HttpStatusCode.Created);
        var id = created.GetProperty("sheet").GetProperty("id").GetGuid();
        await Action(id, "reconcile");
        await ExecuteAsync("""
            INSERT INTO contract.addendum(id,contract_id,number,seq,type,effective_from,changes,status,applied_at,created_by,updated_by)
            VALUES(gen_random_uuid(),@contract,@number,1,'PRICE_CHANGE','2026-03-16',
                '{"type":"PRICE_CHANGE","lines":[{"serviceCode":"CONT20_HANDLING","newUnitPrice":700000,"currency":"VND"}]}',
                'APPLIED',now(),@actor,@actor);
            """, new { contract, number = $"PRICE-READINESS-{contract}", actor = SeedUser.SALES01.Id });

        using var client = ClientAs(SeedUser.ACC01);
        using var preview = await client.GetAsync($"/api/v1/payment-sheets/create-options?contractId={contract}&periodId={period}");
        Assert.Equal(HttpStatusCode.Conflict, preview.StatusCode);
        Assert.Contains("PRC_ADDENDUM_NOT_READY", await preview.Content.ReadAsStringAsync());
        var version = await ScalarAsync<long>("SELECT version FROM billing.payment_sheet WHERE id=@id", new { id });
        var submit = await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/submit", new { expectedVersion = version }, HttpStatusCode.Conflict);
        Assert.Contains("PRC_ADDENDUM_NOT_READY", submit.GetRawText());
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM workflow.workflow_instance WHERE document_id=@id", new { id }));
    }

    [Fact]
    public async Task RejectsForgedQuantityStaleLockAndWrongPermissionWithoutPartialWrites()
    {
        var (contract, period) = await Input();
        var options = await Options(contract, period);
        await Post(SeedUser.ACC01, "/api/v1/payment-sheets", Request(contract, period, options, forge: true), HttpStatusCode.UnprocessableEntity);
        await Post(SeedUser.ACC01, "/api/v1/payment-sheets", Request(contract, period, options, lockSeq: 0), HttpStatusCode.UnprocessableEntity);
        await Post(SeedUser.OPS01, "/api/v1/payment-sheets", Request(contract, period, options), HttpStatusCode.Forbidden);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM billing.payment_sheet WHERE contract_id=@contract", new { contract }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM pricing.price_usage WHERE contract_id=@contract", new { contract }));
    }

    [Fact]
    public async Task RejectsOpenPeriodAndProducesMandatoryZeroLine()
    {
        var (contract, period) = await Input(locked: false);
        using var client = ClientAs(SeedUser.ACC01);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/api/v1/payment-sheets/create-options?contractId={contract}&periodId={period}")).StatusCode);
        var zero = await Input(zero: true);
        var options = await Options(zero.Contract, zero.Period);
        var created = await Post(SeedUser.ACC01, "/api/v1/payment-sheets", Request(zero.Contract, zero.Period, options), HttpStatusCode.Created);
        Assert.Equal(0m, created.GetProperty("sheet").GetProperty("grandTotal").GetDecimal());
        Assert.True(created.GetProperty("lines")[0].GetProperty("mandatory").GetBoolean());
    }

    [Theory]
    [InlineData("no-activation")]
    [InlineData("currency")]
    [InlineData("uom")]
    [InlineData("missing-price")]
    public async Task RejectsInvalidUpstreamInputWithoutPersistingBilling(string scenario)
    {
        var (contract, period) = await Input(split: scenario == "uom");
        var options = await Options(contract, period);
        var body = Request(contract, period, options);
        switch (scenario)
        {
            case "no-activation":
                await ExecuteAsync("""
                    UPDATE contract.contract SET status='APPROVED',activated_at=NULL WHERE id=@contract;
                    DELETE FROM contract.contract_active_period WHERE contract_id=@contract
                    """, new { contract });
                break;
            case "currency":
                await ExecuteAsync("UPDATE contract.contract SET currency='USD' WHERE id=@contract", new { contract });
                break;
            case "uom":
                await ExecuteAsync("UPDATE pricing.price_list_line SET uom='TON' WHERE price_list_id IN (SELECT id FROM pricing.price_list WHERE scope='CONTRACT' AND scope_id=@contract)", new { contract });
                break;
            case "missing-price":
                await ExecuteAsync("""
                    INSERT INTO contract.contract_service(id,contract_id,service_code,mandatory,valid_from)
                    VALUES(gen_random_uuid(),@contract,'LIFT-CONT45',true,'2026-01-01')
                    """, new { contract });
                break;
        }
        await Post(SeedUser.ACC01, "/api/v1/payment-sheets", body, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM billing.payment_sheet WHERE contract_id=@contract", new { contract }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM pricing.price_usage WHERE contract_id=@contract", new { contract }));
    }

    [Fact]
    public async Task ConcurrentCreateKeepsOneOriginalAndRollsBackLosingPriceUsage()
    {
        var (contract, period) = await Input();
        var options = await Options(contract, period);
        var body = JsonSerializer.Serialize(Request(contract, period, options));
        using var first = ClientAs(SeedUser.ACC01);
        using var second = ClientAs(SeedUser.ACC01);
        var results = await Task.WhenAll(
            first.SendAsync(Json(HttpMethod.Post, "/api/v1/payment-sheets", body, Guid.NewGuid().ToString())),
            second.SendAsync(Json(HttpMethod.Post, "/api/v1/payment-sheets", body, Guid.NewGuid().ToString())));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.UnprocessableEntity);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM billing.payment_sheet WHERE contract_id=@contract", new { contract }));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM pricing.price_usage WHERE contract_id=@contract", new { contract }));
        foreach (var result in results) result.Dispose();
    }

    private async Task<JsonElement> NewSheet()
    {
        var (contract, period) = await Input();
        return await Post(SeedUser.ACC01, "/api/v1/payment-sheets", Request(contract, period, await Options(contract, period)), HttpStatusCode.Created);
    }
    private async Task<JsonElement> Action(Guid id, string action)
    {
        var version = await ScalarAsync<long>("SELECT version FROM billing.payment_sheet WHERE id=@id", new { id });
        return await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/{action}", new { expectedVersion = version });
    }
    private async Task Act(Guid id, SeedUser actor, string action = "approve")
    {
        var instance = await ScalarAsync<Guid>("SELECT workflow_instance_id FROM billing.payment_sheet WHERE id=@id", new { id });
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING' ORDER BY step_order LIMIT 1", new { instance });
        await Post(actor, $"/api/v1/workflow-instances/{instance}/steps/{step}/{action}", new { comment = "Billing integration review" });
    }
    private async Task<Guid> ApproveSheet()
    {
        var data = await NewSheet(); var id = data.GetProperty("sheet").GetProperty("id").GetGuid();
        await Action(id, "reconcile"); await Action(id, "submit");
        await Act(id, SeedUser.CHIEFACC); await Act(id, SeedUser.DIRECTOR);
        return id;
    }
    private async Task<SigningSessionView> Session(Guid id)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            var signing = scope.ServiceProvider.GetRequiredService<ISigningService>();
            var session = await signing.LatestAsync("PAYMENT_SHEET", id, SystemUser.Instance);
            if (session is not null) return session;
            await Task.Delay(100);
        }
        throw new Exception("Approval outbox did not create a signing session");
    }
    private async Task ApplySigning(Guid id, string status)
    {
        var session = await Session(id);
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct =>
        {
            var repo = sp.GetRequiredService<SigningRepository>();
            var row = (await repo.GetAsync(session.Id, ct, true))!;
            row.Status = "IN_PROGRESS"; row.EnvelopeId = "billing-envelope-" + row.Id;
            await repo.SaveAsync(row, sp.GetRequiredService<IBusinessClock>().Now(), ct);
            await sp.GetRequiredService<SigningService>().ApplyAsync(row,
                new(Guid.NewGuid().ToString(), row.EnvelopeId, status, DateTimeOffset.UtcNow,
                    status == "SIGNED" ? new("https://provider.example/signed.pdf", SigningFileStore.Hash(BillingIntegrationFixture.SignedPdf)) : null,
                    status == "FAILED" ? "Integration simulated failure" : null), "WEBHOOK", ct);
        });
    }

    [Fact]
    public async Task EditReconcileSubmitApproveSignIssueUsesRealWorkflowStorageAndAudit()
    {
        var data = await NewSheet(); var sheet = data.GetProperty("sheet"); var id = sheet.GetProperty("id").GetGuid();
        var line = data.GetProperty("lines")[0].GetProperty("id").GetGuid();
        using var client = ClientAs(SeedUser.ACC01);
        using var edit = await client.SendAsync(Json(HttpMethod.Patch, $"/api/v1/payment-sheets/{id}/lines/{line}",
            JsonSerializer.Serialize(new { delta = -100000, reason = "Chiet khau theo bien ban", expectedVersion = 0 })));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, edit.StatusCode);
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/submit", new { expectedVersion = 0 }, HttpStatusCode.Conflict);
        await Action(id, "reconcile"); var submitted = await Action(id, "submit");
        Assert.Equal("UNDER_REVIEW", submitted.GetProperty("sheet").GetProperty("status").GetString());
        var period = sheet.GetProperty("periodId").GetGuid();
        await Post(SeedUser.OPSLEAD, $"/api/v1/volume-periods/{period}/reopen", new { reason = "Cannot reopen held source" }, HttpStatusCode.Conflict);
        await Act(id, SeedUser.CHIEFACC); await Act(id, SeedUser.DIRECTOR);
        var session = await Session(id);
        Assert.NotEmpty(await ReadOriginal(session));
        await ApplySigning(id, "SIGNED");
        var issued = await Action(id, "issue");
        Assert.Equal("ISSUED", issued.GetProperty("sheet").GetProperty("status").GetString());
        Assert.Equal(3510000m, issued.GetProperty("sheet").GetProperty("grandTotal").GetDecimal());
        Assert.True(await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE root_type='PAYMENT_SHEET' AND root_id=@id", new { id }) >= 8);
        for (var i = 0; i < 50 && await CountAsync("SELECT count(*) FROM notification.notification WHERE link=@link", new { link = $"/billing/{id}" }) < 2; i++) await Task.Delay(100);
        Assert.True(await CountAsync("SELECT count(*) FROM notification.notification WHERE link=@link", new { link = $"/billing/{id}" }) >= 2);
        using var lateEdit = await client.SendAsync(Json(HttpMethod.Patch, $"/api/v1/payment-sheets/{id}/lines/{line}",
            JsonSerializer.Serialize(new { delta = 0, reason = "No edit after approval", expectedVersion = issued.GetProperty("sheet").GetProperty("version").GetInt64() })));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, lateEdit.StatusCode);
    }
    private async Task<byte[]> ReadOriginal(SigningSessionView session)
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var content = await scope.ServiceProvider.GetRequiredService<SigningFileStore>().ReadAsync(session.FileId, default);
        Assert.True(content.AsSpan(0, 5).SequenceEqual("%PDF-"u8));
        Assert.True(content.Length > 1000);
        return content;
    }
    [Fact]
    public async Task SourceCorrectionRecalculatesLockedVolumeAndPreservesBeforeAfterAudit()
    {
        var data = await NewSheet(); var sheet = data.GetProperty("sheet"); var id = sheet.GetProperty("id").GetGuid();
        var period = sheet.GetProperty("periodId").GetGuid();
        await Action(id, "reconcile");
        var correction = await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/request-correction", new { expectedVersion = 1, reason = "Sai san luong - Khai thac doi chieu bien ban" });
        Assert.Equal("Sai san luong - Khai thac doi chieu bien ban", correction.GetProperty("pendingCorrection").GetProperty("reason").GetString());
        Assert.Equal("CALCULATED", await ScalarAsync<string>("SELECT status FROM billing.payment_sheet WHERE id=@id", new { id }));
        using (var accClient = ClientAs(SeedUser.ACC01))
        {
            var detailResponse = await accClient.GetAsync($"/api/v1/payment-sheets/{id}");
            var detailJson = JsonDocument.Parse(await detailResponse.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("Sai san luong - Khai thac doi chieu bien ban", detailJson.GetProperty("pendingCorrection").GetProperty("reason").GetString());
        }
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/reconcile", new { expectedVersion = 2 }, HttpStatusCode.Conflict);
        await Post(SeedUser.OPSLEAD, $"/api/v1/volume-periods/{period}/reopen", new { reason = "Sua san luong theo bien ban" });
        await Post(SeedUser.OPS01, $"/api/v1/volume-periods/{period}/records:batch", new[]
        { new { serviceCode = "CONT20_HANDLING", occurredOn = "2026-03-22", quantity = 1, uom = "CONT20", status = "PENDING_RECONCILE" } });
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/recalculate", new { expectedVersion = 2, reason = "Tinh lai theo bien ban da sua" }, HttpStatusCode.Conflict);
        await Post(SeedUser.OPS01, $"/api/v1/volume-periods/{period}/records:confirm", new { all = true });
        await Post(SeedUser.OPSLEAD, $"/api/v1/volume-periods/{period}/lock", new { });
        var recalculated = await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/recalculate", new { expectedVersion = 2, reason = "Tinh lai theo bien ban da sua" });
        Assert.Equal(JsonValueKind.Null, recalculated.GetProperty("pendingCorrection").ValueKind);
        Assert.Equal(4212000m, recalculated.GetProperty("sheet").GetProperty("grandTotal").GetDecimal());
        Assert.Equal(2, recalculated.GetProperty("sheet").GetProperty("volumeLockSeq").GetInt32());
        Assert.Equal("CALCULATED", recalculated.GetProperty("sheet").GetProperty("status").GetString());
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE root_id=@id AND action='RECALCULATED' AND before IS NOT NULL AND after IS NOT NULL", new { id }));
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/recalculate", new { expectedVersion = 2, reason = "Thu yeu cau voi phien ban cu" }, HttpStatusCode.Conflict);
        await Action(id, "reconcile"); await Action(id, "submit");
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/recalculate", new { expectedVersion = await ScalarAsync<long>("SELECT version FROM billing.payment_sheet WHERE id=@id", new { id }), reason = "Khong sua trong khi dang duyet" }, HttpStatusCode.Conflict);
    }
    [Fact]
    public async Task RevisionRequiresReconciliationAndReusesOneWorkflow()
    {
        var data = await NewSheet(); var id = data.GetProperty("sheet").GetProperty("id").GetGuid();
        await Action(id, "reconcile"); await Action(id, "submit");
        await Act(id, SeedUser.CHIEFACC, "request-revision");
        Assert.Equal("REVISION", await ScalarAsync<string>("SELECT status FROM billing.payment_sheet WHERE id=@id", new { id }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM volume.billing_hold WHERE sheet_id=@id AND released_at IS NULL", new { id }));
        await Action(id, "reconcile"); await Action(id, "submit");
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM workflow.workflow_instance WHERE document_id=@id", new { id }));
        Assert.Equal(2, await ScalarAsync<int>("SELECT round FROM workflow.workflow_instance WHERE document_id=@id", new { id }));
    }
    [Fact]
    public async Task FailedSigningReturnsApprovedCanRetryAndLateCallbackCannotOverwrite()
    {
        var id = await ApproveSheet(); var first = await Session(id);
        await ApplySigning(id, "FAILED");
        Assert.Equal("APPROVED", await ScalarAsync<string>("SELECT status FROM billing.payment_sheet WHERE id=@id", new { id }));
        await Post(SeedUser.DIRECTOR, $"/api/v1/payment-sheets/{id}/send-esign", new { });
        var next = await Session(id); Assert.NotEqual(first.Id, next.Id);
        await using (var scope = Fixture.App.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<BillingService>().SigningCallbackAsync(id, first.Id, "SIGNED", Guid.NewGuid(), "stale", null, default);
        Assert.Equal("SIGNING", await ScalarAsync<string>("SELECT status FROM billing.payment_sheet WHERE id=@id", new { id }));
        await ApplySigning(id, "SIGNED"); await Action(id, "issue");
    }
    [Fact]
    public async Task CreditCannotExceedOriginalAndAdjustmentHasOwnApprovalSigningAndIssue()
    {
        var id = await ApproveSheet(); await ApplySigning(id, "SIGNED"); await Action(id, "issue");
        var sourceLine = await ScalarAsync<Guid>("SELECT id FROM billing.payment_sheet_line WHERE sheet_id=@id LIMIT 1", new { id });
        var adjustment = await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/adjustments", new { effect = "CREDIT", reason = "Giam san luong da tinh thua" });
        var adjustmentId = adjustment.GetProperty("sheet").GetProperty("id").GetGuid();
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{adjustmentId}/adjustment-lines", new { originalLineId = sourceLine, quantity = 6, expectedVersion = 0 }, HttpStatusCode.UnprocessableEntity);
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{adjustmentId}/adjustment-lines", new { originalLineId = sourceLine, quantity = 2, expectedVersion = 0 });
        await Action(adjustmentId, "reconcile"); await Action(adjustmentId, "submit");
        await Act(adjustmentId, SeedUser.CHIEFACC); await Act(adjustmentId, SeedUser.DIRECTOR);
        await ApplySigning(adjustmentId, "SIGNED"); var issued = await Action(adjustmentId, "issue");
        Assert.Equal(1404000m, issued.GetProperty("sheet").GetProperty("grandTotal").GetDecimal());
        Assert.Equal(3510000m, await ScalarAsync<decimal>("SELECT grand_total FROM billing.payment_sheet WHERE id=@id", new { id }));
        var second = await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{id}/adjustments", new { effect = "CREDIT", reason = "Giam tiep nhung khong vuot goc" });
        var secondId = second.GetProperty("sheet").GetProperty("id").GetGuid();
        await Post(SeedUser.ACC01, $"/api/v1/payment-sheets/{secondId}/adjustment-lines", new { originalLineId = sourceLine, quantity = 4, expectedVersion = 0 }, HttpStatusCode.UnprocessableEntity);
    }
}
