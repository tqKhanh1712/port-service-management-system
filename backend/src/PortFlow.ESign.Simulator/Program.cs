using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Dapper;

using Npgsql;

using PortFlow.Shared.Documents;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Simulator:ListenUrl"] ?? "http://localhost:8090");
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 36 * 1024 * 1024);
builder.Services.AddSingleton(NpgsqlDataSource.Create(builder.Configuration["Simulator:Database"] ?? "Host=localhost;Database=portflow;Username=portflow;Password=portflow"));
builder.Services.AddSingleton<SimulatorStore>(); builder.Services.AddHttpClient("callback", c => c.Timeout = TimeSpan.FromSeconds(10)).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<SimulatorWorker>();
var app = builder.Build();
var apiKey = builder.Configuration["Simulator:ApiKey"] ?? ""; var secret = builder.Configuration["Simulator:WebhookSecret"] ?? "";
if (apiKey.Length < 16 || secret.Length < 32) throw new InvalidOperationException("Configure Simulator:ApiKey (16+ chars) and WebhookSecret (32+ chars)");
app.Use(async (context, next) =>
{
    var supplied = Encoding.UTF8.GetBytes(context.Request.Headers["X-Api-Key"].ToString());
    if (!CryptographicOperations.FixedTimeEquals(supplied, Encoding.UTF8.GetBytes(apiKey))) { context.Response.StatusCode = 401; return; }
    await next(context);
});
app.MapGet("/health", () => Results.Ok(new { status = "UP", simulated = true }));
app.MapPost("/envelopes", async (EnvelopeRequest request, SimulatorStore store, HttpContext context) =>
{
    var ct = context.RequestAborted; var config = await store.Config(ct);
    if (Random.Shared.NextDouble() < config.SendErrorRate) return Results.StatusCode(503);
    if (request.ExternalRef == Guid.Empty || request.CallbackUrl != store.CallbackUrl || context.Request.Headers["Idempotency-Key"] != request.ExternalRef.ToString()
        || request.Signers is null || request.Signers.Length == 0) return Results.BadRequest();
    if (string.IsNullOrWhiteSpace(request.DocumentBase64)) return Results.BadRequest();
    byte[] original; try { original = Convert.FromBase64String(request.DocumentBase64); } catch (FormatException) { return Results.BadRequest(); }
    if (original.Length is < 5 or > 26214400 || !original.AsSpan(0, 5).SequenceEqual("%PDF-"u8) || SimulatorStore.Hash(original) != request.Sha256) return Results.BadRequest();
    var hash = SimulatorStore.Hash(JsonSerializer.SerializeToUtf8Bytes(request, SimulatorStore.Json));
    await using var connection = await store.Db.OpenConnectionAsync(ct);
    var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
    await connection.ExecuteAsync(new CommandDefinition("""
        INSERT INTO esign_simulator.envelope(id,external_ref,request_hash,payload,original,status,event_id,occurred_at,due_at)
        VALUES(@id,@ExternalRef,@hash,CAST(@payload AS jsonb),@original,'IN_PROGRESS',@eventId,@now,@due) ON CONFLICT(external_ref) DO NOTHING
        """, new { id, request.ExternalRef, hash, payload = JsonSerializer.Serialize(request, SimulatorStore.Json), original, eventId = Guid.NewGuid(), now, due = now.AddSeconds(config.SignDelaySeconds) }, cancellationToken: ct));
    var found = await connection.QuerySingleAsync<Envelope>(new CommandDefinition(SimulatorStore.Select + " WHERE external_ref=@ExternalRef", new { request.ExternalRef }, cancellationToken: ct));
    return found.RequestHash == hash ? Results.Ok(new { envelopeId = found.Id }) : Results.Conflict(new { errorCode = "SIM_EXTERNAL_REF_REUSED" });
});
app.MapGet("/envelopes/{id:guid}", async (Guid id, SimulatorStore store, CancellationToken ct) =>
{
    var envelope = await store.Find(id, ct); return envelope is null ? Results.NotFound() : Results.Ok(store.Event(envelope));
});
app.MapGet("/envelopes/{id:guid}/signed.pdf", async (Guid id, SimulatorStore store, CancellationToken ct) =>
{
    var envelope = await store.Find(id, ct); return envelope?.Signed is null ? Results.NotFound() : Results.File(envelope.Signed, "application/pdf", "signed-simulation.pdf");
});
app.MapDelete("/envelopes/{id:guid}", async (Guid id, SimulatorStore store, CancellationToken ct) => await store.Change(id, "CANCELLED", ct) ? Results.Ok() : Results.Conflict());
app.MapGet("/admin/config", async (SimulatorStore store, CancellationToken ct) => await store.Config(ct));
app.MapPut("/admin/config", async (SimulatorConfig config, SimulatorStore store, CancellationToken ct) =>
{
    if (config.SignDelaySeconds is < 0 or > 86400 || new[] { config.FailureRate, config.SendErrorRate, config.DuplicateWebhookRate, config.BadSignatureRate }.Any(n => !double.IsFinite(n) || n < 0 || n > 1)) return Results.BadRequest();
    await using var connection = await store.Db.OpenConnectionAsync(ct);
    await connection.ExecuteAsync(new CommandDefinition("UPDATE esign_simulator.config SET payload=CAST(@payload AS jsonb) WHERE id=1", new { payload = JsonSerializer.Serialize(config, SimulatorStore.Json) }, cancellationToken: ct)); return Results.Ok(config);
});
app.MapPost("/admin/envelopes/{id:guid}/force", async (Guid id, string status, SimulatorStore store, CancellationToken ct) =>
{
    if (status is not ("SIGNED" or "FAILED")) return Results.BadRequest(); return await store.Change(id, status, ct) ? Results.Ok() : Results.Conflict();
});
app.Run();

public sealed record SimSigner(Guid UserId, string Name, string Email, int Order);
public sealed record EnvelopeRequest(Guid ExternalRef, string DocumentBase64, string Sha256, SimSigner[] Signers, string CallbackUrl);
public sealed record SimulatorConfig(int SignDelaySeconds = 10, double FailureRate = 0, double SendErrorRate = 0, double DuplicateWebhookRate = 0, bool OutOfOrder = false, bool DropWebhook = false, double BadSignatureRate = 0);
public sealed record Envelope(Guid Id, string RequestHash, string Payload, byte[] Original, byte[]? Signed, string Status, Guid EventId, DateTime OccurredAt, DateTime DueAt, bool Delivered);
public sealed class SimulatorStore(NpgsqlDataSource db, IConfiguration configuration)
{
    public NpgsqlDataSource Db => db;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string CallbackUrl => configuration["Simulator:CallbackUrl"] ?? "http://localhost:8080/api/v1/webhooks/esign";
    public string PublicUrl => configuration["Simulator:PublicUrl"] ?? "http://localhost:8090";
    public const string Select = "SELECT id,request_hash AS RequestHash,payload::text AS Payload,original,signed,status,event_id AS EventId,occurred_at AS OccurredAt,due_at AS DueAt,delivered FROM esign_simulator.envelope";
    public static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    public async Task<SimulatorConfig> Config(CancellationToken ct) { await using var c = await db.OpenConnectionAsync(ct); return JsonSerializer.Deserialize<SimulatorConfig>(await c.QuerySingleAsync<string>(new CommandDefinition("SELECT payload::text FROM esign_simulator.config WHERE id=1", cancellationToken: ct)), Json)!; }
    public async Task<Envelope?> Find(Guid id, CancellationToken ct) { await using var c = await db.OpenConnectionAsync(ct); return await c.QuerySingleOrDefaultAsync<Envelope>(new CommandDefinition(Select + " WHERE id=@id", new { id }, cancellationToken: ct)); }
    public object Event(Envelope e, string? status = null) => new
    {
        eventId = e.EventId.ToString() + (status is null ? "" : "-late"),
        envelopeId = e.Id,
        status = status ?? e.Status,
        occurredAt = e.OccurredAt,
        signedDocument = e.Signed is null ? null : new { url = $"{PublicUrl.TrimEnd('/')}/envelopes/{e.Id}/signed.pdf", sha256 = Hash(e.Signed) },
        reason = e.Status == "FAILED" ? "SIMULATED_DECLINED" : null
    };
    public async Task<bool> Change(Guid id, string status, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var e = await c.QuerySingleOrDefaultAsync<Envelope>(new CommandDefinition(Select + " WHERE id=@id FOR UPDATE", new { id }, tx, cancellationToken: ct));
        if (e is null || e.Status != "IN_PROGRESS") return e?.Status == status;
        await ChangeLocked(c, tx, e, status, ct); await tx.CommitAsync(ct); return true;
    }
    public async Task ChangeLocked(NpgsqlConnection c, NpgsqlTransaction tx, Envelope e, string status, CancellationToken ct)
    {
        var request = JsonSerializer.Deserialize<EnvelopeRequest>(e.Payload, Json)!; byte[]? signed = null;
        if (status == "SIGNED") signed = PdfDocuments.AppendSimulationPage(e.Original, new[] { "Phiên ký: " + e.Id, "SHA-256 tài liệu gốc: " + Hash(e.Original), "Thời điểm: " + DateTimeOffset.UtcNow.ToString("O") }.Concat(request.Signers.Select(s => $"Người ký giả lập: {s.Name} ({s.Email})")));
        await c.ExecuteAsync(new CommandDefinition("UPDATE esign_simulator.envelope SET status=@status,signed=@signed,event_id=@eventId,occurred_at=@now,due_at=@now,delivered=false WHERE id=@Id", new { e.Id, status, signed, eventId = Guid.NewGuid(), now = DateTimeOffset.UtcNow }, tx, cancellationToken: ct));
    }
}
public sealed class SimulatorWorker(SimulatorStore store, IHttpClientFactory clients, IConfiguration configuration, ILogger<SimulatorWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested) { try { await Tick(ct); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; } catch (Exception ex) { log.LogWarning(ex, "Simulator tick failed: {Type}", ex.GetType().Name); } await Task.Delay(1000, ct); }
    }
    private async Task Tick(CancellationToken ct)
    {
        var config = await store.Config(ct); await using var c = await store.Db.OpenConnectionAsync(ct); await using var tx = await c.BeginTransactionAsync(ct);
        var e = await c.QueryFirstOrDefaultAsync<Envelope>(new CommandDefinition(SimulatorStore.Select + " WHERE delivered=false AND due_at<=@now ORDER BY due_at LIMIT 1 FOR UPDATE SKIP LOCKED", new { now = DateTimeOffset.UtcNow }, tx, cancellationToken: ct));
        if (e is null) return;
        if (e.Status == "IN_PROGRESS")
        {
            await store.ChangeLocked(c, tx, e, Random.Shared.NextDouble() < config.FailureRate ? "FAILED" : "SIGNED", ct); await tx.CommitAsync(ct); return;
        }
        if (config.DropWebhook) { await c.ExecuteAsync(new CommandDefinition("UPDATE esign_simulator.envelope SET delivered=true WHERE id=@Id", new { e.Id }, tx, cancellationToken: ct)); await tx.CommitAsync(ct); return; }
        var client = clients.CreateClient("callback");
        async Task<bool> Send(object value)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(value, SimulatorStore.Json); var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
            var secret = configuration["Simulator:WebhookSecret"]!; byte[] data = [.. Encoding.UTF8.GetBytes(ts + "."), .. body];
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), data));
            if (Random.Shared.NextDouble() < config.BadSignatureRate) signature = new string('0', 64);
            using var request = new HttpRequestMessage(HttpMethod.Post, store.CallbackUrl) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new("application/json"); request.Headers.Add("X-ESign-Provider", "simulator"); request.Headers.Add("X-ESign-Timestamp", ts); request.Headers.Add("X-ESign-Signature", "v1=" + signature);
            using var response = await client.SendAsync(request, ct); return response.IsSuccessStatusCode;
        }
        var ok = await Send(store.Event(e)); if (ok && Random.Shared.NextDouble() < config.DuplicateWebhookRate) { await Send(store.Event(e)); await Send(store.Event(e)); }
        if (ok && config.OutOfOrder) await Send(store.Event(e, "IN_PROGRESS"));
        await c.ExecuteAsync(new CommandDefinition("UPDATE esign_simulator.envelope SET delivered=@ok,callback_attempts=callback_attempts+1,due_at=@next WHERE id=@Id", new { e.Id, ok, next = DateTimeOffset.UtcNow.AddSeconds(15) }, tx, cancellationToken: ct)); await tx.CommitAsync(ct);
    }
}
