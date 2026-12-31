using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PortFlow.Tests.Support;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Volume;

/// <summary>Real HTTP calls and a real database. Every test works on its own contract.</summary>
public abstract class VolumeScenario(IntegrationFixture fixture) : IntegrationTest(fixture)
{
    protected const string Service = "CONT20_HANDLING";
    private static readonly Guid Customer = Guid.Parse("0192f0b0-0000-7000-8000-000000000001");

    protected static string Periods => "/api/v1/volume-periods";

    protected async Task<Guid> ActiveContractAsync()
    {
        var id = Guid.NewGuid();
        await ExecuteAsync("""
            INSERT INTO contract.contract (id, number, customer_id, title, effective_from, effective_to, value, currency,
                payment_days, payment_method, status, requires_esign, signing_state, owner_department_id,
                approved_at, activated_at, created_by, updated_by)
            VALUES (@id, @number, @customer, 'Volume integration', '2026-01-01', '2026-12-31', 0, 'VND', 30, 'BANK_TRANSFER',
                'ACTIVE', false, 'NOT_REQUIRED', @department, '2026-01-01', '2026-01-01', @sales, @sales);
            INSERT INTO contract.contract_service (id, contract_id, service_code, mandatory, valid_from)
            VALUES (gen_random_uuid(), @id, @service, true, '2026-01-01');
            INSERT INTO contract.contract_terms (id, contract_id, valid_from, effective_to, payment_days, payment_method)
            VALUES (gen_random_uuid(), @id, '2026-01-01', '2026-12-31', 30, 'BANK_TRANSFER');
            INSERT INTO contract.contract_active_period (id, contract_id, valid_from, valid_to, reason, recorded_at)
            VALUES (gen_random_uuid(), @id, '2026-01-01', '2026-12-31', 'ACTIVATION', now());
            """, new
        {
            id, number = $"IT-{id:N}"[..20], customer = Customer, department = SeedUser.DEPT_KD,
            sales = SeedUser.SALES01.Id, service = Service,
        });
        return id;
    }

    protected Task<HttpResponseMessage> CreatePeriodAsync(Guid contract, string from = "2026-10-01", string to = "2026-10-31") =>
        PostAsync(SeedUser.OPS01, Periods, new { contractId = contract, customerId = Customer, periodFrom = from, periodTo = to });

    protected async Task<Guid> OpenPeriodAsync() =>
        (await OkAsync(await CreatePeriodAsync(await ActiveContractAsync()))).GetProperty("id").GetGuid();

    protected Task<HttpResponseMessage> RecordAsync(Guid period, decimal quantity, string kind = "ACTUAL",
        Guid? parent = null, string status = "CONFIRMED") =>
        PostAsync(SeedUser.OPS01, $"{Periods}/{period}/records:batch", new[]
        {
            new { serviceCode = Service, occurredOn = "2026-10-05", quantity, uom = "CONT20", recordKind = kind, parentRecordId = parent, status },
        });

    protected Task<HttpResponseMessage> LockAsync(Guid period, SeedUser? user = null) =>
        PostAsync(user ?? SeedUser.OPSLEAD, $"{Periods}/{period}/lock");

    protected async Task<Guid> LockedPeriodAsync()
    {
        var period = await OpenPeriodAsync();
        await OkAsync(await RecordAsync(period, 8));
        await OkAsync(await LockAsync(period));
        return period;
    }

    protected Task<HttpResponseMessage> ReopenAsync(Guid period, string reason = "Khách hàng báo sai số lượng") =>
        PostAsync(SeedUser.OPSLEAD, $"{Periods}/{period}/reopen", new { reason });

    protected Task<HttpResponseMessage> HoldAsync(Guid period, Guid sheet, int lockSeq) =>
        PostAsync(SeedUser.ACC01, $"{Periods}/{period}/holds", new { sheetId = sheet, expectedLockSeq = lockSeq });

    protected Task<HttpResponseMessage> UploadAsync(Guid period, string csv)
    {
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Periods}/{period}/imports")
        {
            Content = new MultipartFormDataContent { { file, "file", "volume.csv" } },
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return ClientAs(SeedUser.OPS01).SendAsync(request);
    }

    protected Task<HttpResponseMessage> PostAsync(SeedUser user, string url, object? body = null) =>
        SendAsync(user, HttpMethod.Post, url, body);

    protected Task<HttpResponseMessage> SendAsync(SeedUser user, HttpMethod method, string url, object? body = null) =>
        ClientAs(user).SendAsync(Json(method, url, body is null ? null : JsonSerializer.Serialize(body), Guid.NewGuid().ToString()));

    protected static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    protected static async Task RejectedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, await ErrorCodeAsync(response));
    }
}
