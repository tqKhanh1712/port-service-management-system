using PortFlow.Shared.Audit;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql;
using NSubstitute;
using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Contract.Infrastructure;
using PortFlow.Customer.Api;
using PortFlow.ESign;
using PortFlow.ESign.Api;
using PortFlow.ESign.Application;
using PortFlow.ESign.Infrastructure;
using PortFlow.Identity.Api;
using PortFlow.Shared;
using PortFlow.Shared.Events;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Workflow.Api;
using PortFlow.Workflow.Api.Events;
using Testcontainers.Minio;
using Testcontainers.PostgreSql;

namespace PortFlow.Tests.Contract;

/// <summary>Real F04/F08 services, PostgreSQL and MinIO. Starts from an approved artifact fixture;
/// calls the approval listener and provider-result application directly. Provider download is a test stub.
/// Uses only the real Shared/Contract/ESign DDL below; does not certify full Flyway migration or HTTP/Keycloak.</summary>
[Trait("Category", "Integration")]
public sealed class ContractSigningBridgeIT : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17").Build();
    private readonly MinioContainer minio = new MinioBuilder("cgr.dev/chainguard/minio:latest")
        .WithUsername("portflow").WithPassword("portflow-secret").Build();
    private ServiceProvider services = null!;
    private readonly Clock clock = new();
    private static readonly byte[] Original = "%PDF-1.4\napproved original"u8.ToArray();
    private static readonly byte[] Signed = "%PDF-1.4\napproved original plus signature"u8.ToArray();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(postgres.StartAsync(), minio.StartAsync());
        await using var connection = new NpgsqlConnection(postgres.GetConnectionString());
        await connection.OpenAsync();
        string[] ddl = ["V2026_10_19_0900__shared_init.sql", "V2026_10_27_0910__contract_init.sql",
            "V2026_10_28_0900__contract_approved_document.sql", "V2026_10_29_0900__contract_temporal_rules.sql",
            "V2026_11_10_0900__esign_init.sql", "V2026_11_10_0910__esign_durable_webhooks.sql",
            "V2026_11_10_0940__esign_recovery.sql"];
        foreach (var file in ddl)
            await connection.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", "migration", file)));

        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "test" });
        b.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portflow:Datasource:Url"] = postgres.GetConnectionString(),
            ["Portflow:Storage:Endpoint"] = minio.GetConnectionString(),
            ["Portflow:Storage:AccessKey"] = "portflow",
            ["Portflow:Storage:SecretKey"] = "portflow-secret"
        });
        b.AddPortFlowShared();
        b.Services.AddSingleton(Substitute.For<IAuditAppender>());
        b.AddPortFlowESign();
        PortFlow.Contract.ContractModule.AddPortFlowContract(b);
        b.Services.AddSingleton<IBusinessClock>(clock);
        b.Services.AddSingleton(Substitute.For<IDataScopeQuery>());
        var directory = Substitute.For<IUserDirectory>();
        directory.FindActiveByRoleAsync("DIRECTOR", Arg.Any<CancellationToken>())
            .Returns(new[] { new UserRef(Guid.NewGuid(), "director", "Director", null, "director@example.test") });
        b.Services.AddSingleton(directory);
        b.Services.AddSingleton(Substitute.For<ICustomerQuery>());
        b.Services.AddSingleton(Substitute.For<IContractServiceCatalog>());
        b.Services.AddSingleton(Substitute.For<IWorkflowService>());
        b.Services.AddSingleton(Substitute.For<IDocumentTypeQuery>());
        var current = Substitute.For<ICurrentUserProvider>(); current.Current().Returns(SystemUser.Instance);
        b.Services.AddSingleton(current);
        var provider = Substitute.For<IESignProvider>();
        provider.DownloadAsync(Arg.Any<SignedDocument>(), Arg.Any<CancellationToken>()).Returns(Signed);
        b.Services.AddSingleton(provider);
        services = b.Services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("today")]
    [InlineData("future")]
    [InlineData("late")]
    [InlineData("cancelled")]
    [InlineData("badHash")]
    public async Task Approved_event_creates_one_bound_session_and_signed_callback_preserves_original(string scenario)
    {
        var today = ((IBusinessClock)clock).Today();
        var from = scenario == "future" ? today.PlusDays(2) : today.PlusDays(-1);
        var c = ContractDomainTests.Create(ContractDomainTests.Draft(from, today.PlusDays(3)));
        c.Submit(SystemUser.SystemId, clock.Now());
        c.MarkApproved(true, clock.Now());
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ContractDbContext>();
            await scope.ServiceProvider.GetRequiredService<ITransactionRunner>().ExecuteAsync(async ct =>
            {
                db.Contracts.Add(c);
                db.ApprovedDocuments.Add(ApprovedDocument.Create("CONTRACT", c.Id, c.Revision, "{}", 2, "fixture", "approved.pdf", Original, clock.Now()));
                await db.SaveChangesAsync(ct);
            });
        }
        var evt = new DocumentApproved(new(Guid.NewGuid(), clock.Now(), SystemUser.SystemId, "System", "bridge-test"),
            Guid.NewGuid(), "CONTRACT", c.Id, SystemUser.SystemId, true, new(c.Number, c.Title, "Customer", c.Value, c.Currency));
        await using (var scope = services.CreateAsyncScope())
        {
            var listener = scope.ServiceProvider.GetRequiredService<ApprovedSigningListener>();
            await listener.HandleAsync(evt, default);
            await listener.HandleAsync(evt, default);
        }
        await using var resultScope = services.CreateAsyncScope();
        var sp = resultScope.ServiceProvider;
        var api = sp.GetRequiredService<ISigningService>();
        var session = (await api.LatestAsync("CONTRACT", c.Id, SystemUser.Instance))!;
        Assert.Equal("PENDING_SEND", session.Status);
        Assert.Equal(SigningFileStore.Hash(Original), session.FileSha256);
        Assert.Single(session.Signers);
        Assert.Equal(Original, await sp.GetRequiredService<SigningFileStore>().ReadAsync(session.FileId, default));
        // The persisted signer snapshot remains valid if the live directory changes during signing.
        sp.GetRequiredService<IUserDirectory>().FindActiveByRoleAsync("DIRECTOR", Arg.Any<CancellationToken>())
            .Returns(Array.Empty<UserRef>());
        var tx = sp.GetRequiredService<ITransactionRunner>();
        var repo = sp.GetRequiredService<SigningRepository>();
        await tx.ExecuteAsync(async ct =>
        {
            var row = (await repo.GetAsync(session.Id, ct))!;
            row.Status = "IN_PROGRESS"; row.EnvelopeId = "test-envelope";
            await repo.SaveAsync(row, clock.Now(), ct);
        });
        var handler = sp.GetServices<ISignableDocumentHandler>().Single(h => h.DocumentType == "CONTRACT");
        await handler.OnSignedAsync(c.Id, Guid.NewGuid(), Guid.NewGuid(), new string('b', 64), default);
        await handler.OnSigningFailedAsync(c.Id, Guid.NewGuid(), "Old session failure", default);
        Assert.Equal("IN_PROGRESS", (await sp.GetRequiredService<ContractAccess>().ContractAsync(null, c.Id)).SigningState.ToString());
        if (scenario == "late") clock.Days = 4;
        if (scenario == "cancelled")
            await tx.ExecuteAsync(async ct =>
            {
                var parent = await sp.GetRequiredService<ContractAccess>().ContractForUpdateAsync(null, c.Id, ct);
                parent.Cancel("Cancelled before signing callback", SystemUser.SystemId, clock.Now());
                await sp.GetRequiredService<ContractDbContext>().SaveChangesAsync(ct);
            });
        var update = new ProviderEvent("result-1", "test-envelope", "SIGNED", DateTimeOffset.UtcNow,
            new("https://provider.example.test/signed.pdf", scenario == "badHash" ? new string('f', 64) : SigningFileStore.Hash(Signed)), null);
        await tx.ExecuteAsync(async ct =>
        {
            var row = (await repo.GetAsync(session.Id, ct, true))!;
            await sp.GetRequiredService<SigningService>().ApplyAsync(row, update, "WEBHOOK", ct);
        });
        await tx.ExecuteAsync(async ct =>
        {
            var row = (await repo.GetAsync(session.Id, ct, true))!;
            await sp.GetRequiredService<SigningService>().ApplyAsync(row, update, "WEBHOOK", ct);
        });
        var parentResult = await sp.GetRequiredService<ContractAccess>().ContractAsync(null, c.Id);
        Assert.Equal(scenario == "today" ? "ACTIVE" : scenario == "cancelled" ? "CANCELLED" : "APPROVED", parentResult.Status.ToString());
        Assert.Equal(Original, (await sp.GetRequiredService<ContractDocumentService>().FinalContractAsync(c.Id)).Content);
        var latest = (await api.LatestAsync("CONTRACT", c.Id, SystemUser.Instance))!;
        Assert.Equal(scenario == "cancelled" ? "CANCELLED" : scenario == "badHash" ? "FAILED" : "SIGNED", latest.Status);
        if (scenario == "badHash")
        {
            Assert.Null(latest.SignedAt);
            Assert.Null(latest.SignedFileId);
            Assert.Equal("FAILED", parentResult.SigningState.ToString());
        }
        if (scenario != "cancelled" && scenario != "badHash")
        {
            Assert.Equal(clock.Now(), latest.SignedAt);
            Assert.Equal(Signed, await sp.GetRequiredService<SigningFileStore>().ReadAsync(latest.SignedFileId!.Value, default));
        }
        Assert.Equal(1, await repo.CountAsync("CONTRACT", c.Id, default));
    }

    public async Task DisposeAsync()
    {
        if (services is not null) await services.DisposeAsync();
        await Task.WhenAll(postgres.DisposeAsync().AsTask(), minio.DisposeAsync().AsTask());
    }

    private sealed class Clock : IBusinessClock
    {
        public int Days { get; set; }
        public Instant Now() => Instant.FromUtc(2026, 11, 20, 1, 0) + Duration.FromDays(Days);
        public DateTimeZone Zone => IBusinessClock.DefaultZone;
    }
}
