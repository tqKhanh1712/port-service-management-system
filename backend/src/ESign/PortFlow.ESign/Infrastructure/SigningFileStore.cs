using System.Security.Cryptography;

using Dapper;

using Microsoft.Extensions.Options;

using Minio;
using Minio.DataModel.Args;

using PortFlow.ESign.Domain;
using PortFlow.Shared.Config;
using PortFlow.Shared.Id;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Time;

namespace PortFlow.ESign.Infrastructure;

// Internal application storage; public file endpoints must pass document authorization first.
public sealed class SigningFileStore(DbSession db, IOptions<PortFlowOptions> options, IBusinessClock clock, IOptions<SigningOptions> signing) : IDisposable
{
    private readonly string bucket = options.Value.Storage.Bucket;
    private readonly IMinioClient client = Client(options.Value.Storage);
    private readonly IMinioClient publicClient = Client(options.Value.Storage, signing.Value.StoragePublicUrl);
    private static IMinioClient Client(PortFlowOptions.StorageOptions o, string? endpoint = null)
    {
        var uri = new Uri(endpoint ?? o.Endpoint);
        return new MinioClient().WithEndpoint(uri.Host, uri.Port).WithSSL(uri.Scheme == "https")
            .WithCredentials(o.AccessKey, o.SecretKey).WithRegion("us-east-1").Build();
    }
    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static void ValidatePdf(byte[] bytes)
    {
        if (bytes.Length is < 5 or > 26214400 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
            throw SigningRules.Error("SIG_INVALID_PDF", System.Net.HttpStatusCode.UnprocessableEntity);
    }
    public async Task<Guid> PutAsync(Guid sessionId, byte[] bytes, string fileName, Guid actor, CancellationToken ct)
    {
        ValidatePdf(bytes);
        var id = UuidV7.Next(); var key = $"esign/{sessionId}/{id}.pdf";
        if (!await client.BucketExistsAsync(new BucketExistsArgs().WithBucket(bucket), ct))
            await client.MakeBucketAsync(new MakeBucketArgs().WithBucket(bucket), ct);
        using var stream = new MemoryStream(bytes);
        await client.PutObjectAsync(new PutObjectArgs().WithBucket(bucket).WithObject(key).WithStreamData(stream)
            .WithObjectSize(bytes.Length).WithContentType("application/pdf"), ct);
        db.AfterCompletion(committed => committed ? Task.CompletedTask : client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(bucket).WithObject(key)));
        await (await db.OpenAsync(ct)).ExecuteAsync(new CommandDefinition("""
            INSERT INTO shared.attachment(id,entity_type,entity_id,file_name,content_type,storage_key,sha256,size,uploaded_by,uploaded_at,locked)
            VALUES(@id,'SIGNING_SESSION',@sessionId,@fileName,'application/pdf',@key,@hash,@size,@actor,@now,true)
            """, new { id, sessionId, fileName, key, hash = Hash(bytes), size = bytes.Length, actor, now = clock.Now() }, db.Transaction, cancellationToken: ct));
        return id;
    }
    private async Task<string> KeyAsync(Guid id, CancellationToken ct) =>
        await (await db.OpenAsync(ct)).QuerySingleAsync<string>(new CommandDefinition(
            "SELECT storage_key FROM shared.attachment WHERE id=@id AND entity_type='SIGNING_SESSION'", new { id }, db.Transaction, cancellationToken: ct));
    public async Task<byte[]> ReadAsync(Guid id, CancellationToken ct)
    {
        using var result = new MemoryStream();
        await client.GetObjectAsync(new GetObjectArgs().WithBucket(bucket).WithObject(await KeyAsync(id, ct))
            .WithCallbackStream(s =>
            {
                var buffer = new byte[81920]; int count;
                while ((count = s.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (result.Length + count > 26214400) throw SigningRules.Error("SIG_INVALID_PDF");
                    result.Write(buffer, 0, count);
                }
            }), ct);
        if (result.Length > 26214400) throw SigningRules.Error("SIG_INVALID_PDF");
        return result.ToArray();
    }
    public async Task<string> UrlAsync(Guid id, CancellationToken ct) => await publicClient.PresignedGetObjectAsync(
        new PresignedGetObjectArgs().WithBucket(bucket).WithObject(await KeyAsync(id, ct)).WithExpiry(300));
    public void Dispose() { client.Dispose(); publicClient.Dispose(); }
}