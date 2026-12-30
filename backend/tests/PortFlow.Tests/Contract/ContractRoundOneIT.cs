using System.Net;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

using NSubstitute;

using PortFlow.Contract.Api;
using PortFlow.Contract.Application;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Identity.Api;
using PortFlow.Shared.Attachment;
using PortFlow.Shared.Domain;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Security;
using PortFlow.Shared.Time;
using PortFlow.Tests.Support.Security;

namespace PortFlow.Tests.Contract;

public sealed partial class ContractFlowIT
{
    [Theory]
    [InlineData(-1, "APPROVED")]
    [InlineData(0, "ACTIVE")]
    public async Task ApprovalAndLifecycleRespectEndDate(int endOffset, string expected)
    {
        var id = await Create(await Customer(), to: Today.PlusDays(endOffset));
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        Assert.Equal(expected, (await Get(id)).GetProperty("status").GetString());
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IContractLifecycleService>();
        Assert.DoesNotContain(id, await lifecycle.FindDueForActivationAsync(Today, 1000));
        await lifecycle.ActivateAsync(id, Today);
        Assert.Equal(expected, (await Get(id)).GetProperty("status").GetString());
        if (endOffset < 0)
            Assert.Equal(0, await CountAsync("SELECT count(*) FROM shared.event_publication WHERE event_type LIKE '%ContractActivated,%' AND serialized_event LIKE @id", new { id = "%" + id + "%" }));
    }

    [Fact]
    public async Task ExpiredExtensionWithPastNewEndDoesNotPublishActivation()
    {
        var id = await Active(await Customer());
        await ExecuteAsync("UPDATE contract.contract SET effective_from=CAST(@from AS date),effective_to=CAST(@to AS date),status='EXPIRED' WHERE id=@id",
            new { id, from = Iso(Today.PlusDays(-100)), to = Iso(Today.PlusDays(-20)) });
        var before = await CountAsync("SELECT count(*) FROM shared.event_publication WHERE event_type LIKE '%ContractActivated,%' AND serialized_event LIKE @id", new { id = "%" + id + "%" });
        var rejected = await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/addenda",
            JsonSerializer.Serialize(new { type = "EXTENSION", effectiveFrom = Iso(Today), changes = new { newEffectiveTo = Iso(Today.PlusDays(-1)) } }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("EXPIRED", (await Get(id)).GetProperty("status").GetString());
        Assert.Equal(before, await CountAsync("SELECT count(*) FROM shared.event_publication WHERE event_type LIKE '%ContractActivated,%' AND serialized_event LIKE @id", new { id = "%" + id + "%" }));
    }

    [Theory]
    [InlineData("REJECTED")]
    [InlineData("EXPIRED")]
    [InlineData("CANCELLED")]
    public async Task CloneRequiresAnActiveCustomer(string status)
    {
        var customer = await Customer();
        var id = await Create(customer);
        await ExecuteAsync("UPDATE contract.contract SET status=@status,cancel_reason='Test setup' WHERE id=@id", new { id, status });
        await ExecuteAsync("UPDATE customer.customer SET status='SUSPENDED',status_reason='Test setup' WHERE id=@customer", new { customer });
        var response = await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/clone");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("CTR_CUSTOMER_NOT_ACTIVE", await ErrorCodeAsync(response));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM contract.contract WHERE customer_id=@customer", new { customer }));
        await ExecuteAsync("UPDATE customer.customer SET status='ACTIVE' WHERE id=@customer", new { customer });
        var clone = await Expect(await Send(SeedUser.SALES01, HttpMethod.Post, $"/api/v1/contracts/{id}/clone"), HttpStatusCode.Created);
        Assert.Equal(id, clone.GetProperty("supersedesContractId").GetGuid());
    }

    [Fact]
    public async Task DependencyErrorsAbortCreationInsteadOfUsingFallbacks()
    {
        var customer = await Customer();
        var draft = ContractDomainTests.Draft() with { CustomerId = customer };
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var documents = Substitute.For<IDocumentTypeQuery>();
        var documentError = new DomainException(SysErrorCode.SYS_NOT_FOUND, "Missing CONTRACT configuration");
        documents.GetAsync("CONTRACT", Arg.Any<CancellationToken>()).Returns(Task.FromException<DocumentTypeInfo>(documentError));
        var commands = ActivatorUtilities.CreateInstance<ContractCommandService>(services, documents);
        Assert.Same(documentError, await Assert.ThrowsAsync<DomainException>(() => commands.CreateAsync(Actor(), draft)));

        var catalog = Substitute.For<IContractServiceCatalog>();
        var catalogError = new DomainException(SysErrorCode.SYS_INTERNAL, "Catalog unavailable");
        catalog.UnknownOrInactiveAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IReadOnlySet<string>>(catalogError));
        commands = ActivatorUtilities.CreateInstance<ContractCommandService>(services, new ServiceCodeChecker(catalog));
        Assert.Same(catalogError, await Assert.ThrowsAsync<DomainException>(() => commands.CreateAsync(Actor(), draft)));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.contract WHERE customer_id=@customer", new { customer }));
    }

    [Theory]
    [InlineData("CONTRACT")]
    [InlineData("ADDENDUM")]
    public async Task AttachmentDownloadRequiresReadPermissionAndScope(string type)
    {
        var id = type == "CONTRACT" ? await Create(await Customer()) :
            await Addendum(await Active(await Customer()), "PAYMENT_TERMS", Today, new { paymentDays = 45, method = "BANK_TRANSFER" });
        var uploaded = await Expect(await ClientAs(SeedUser.SALES01).SendAsync(AttachmentUpload(type, id)), HttpStatusCode.Created);
        var path = $"/api/v1/attachments/{uploaded.GetProperty("id").GetGuid()}/download-url";
        Assert.Equal(HttpStatusCode.OK, (await ClientAs(SeedUser.SALES01).GetAsync(path)).StatusCode);
        // ADMIN is authenticated and has ALL scope, but deliberately has no Contract.Read.
        var noRead = SeedUser.ADMIN;
        Assert.Equal(HttpStatusCode.Forbidden, (await ClientAs(noRead).GetAsync(path)).StatusCode);
        var outsideId = Guid.NewGuid();
        var outside = SeedUser.SALES01 with
        {
            Department = "KT",
            Id = outsideId,
            Username = "round1-outside-" + outsideId,
            Email = outsideId + "@test.local"
        };
        Assert.Equal(HttpStatusCode.NotFound, (await ClientAs(outside).GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("CONTRACT")]
    [InlineData("ADDENDUM")]
    public async Task UploadSerializesWithSubmitAndApprovalLocksItsAttachment(string type)
    {
        var id = type == "CONTRACT" ? await Create(await Customer()) :
            await Addendum(await Active(await Customer()), "PAYMENT_TERMS", Today, new { paymentDays = 45, method = "BANK_TRANSFER" });
        var enteredStorage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStorage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storage = new GatedStorage(enteredStorage, releaseStorage);
        await using var uploadScope = Fixture.App.Services.CreateAsyncScope();
        var uploadService = AttachmentService(uploadScope.ServiceProvider, storage);
        using var content = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        var file = new FormFile(content, 0, content.Length, "file", "racing.pdf") { Headers = new HeaderDictionary(), ContentType = "application/pdf" };
        var upload = uploadService.UploadAsync(type, id, file);
        HttpResponseMessage submitted;
        Task<HttpResponseMessage>? submit = null;
        try
        {
            await enteredStorage.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var route = type == "CONTRACT" ? $"/api/v1/contracts/{id}/submit" : $"/api/v1/addenda/{id}/submit";
            submit = Send(SeedUser.SALES01, HttpMethod.Post, route);
            var table = type == "CONTRACT" ? "contract" : "addendum";
            await WaitForDocumentLock(table);
            Assert.False(submit.IsCompleted);
        }
        finally
        {
            releaseStorage.TrySetResult();
            await upload.WaitAsync(TimeSpan.FromSeconds(15));
        }
        submitted = await submit!.WaitAsync(TimeSpan.FromSeconds(15));
        await Expect(submitted, HttpStatusCode.Accepted);
        if (type == "CONTRACT")
        {
            var snapshot = await ScalarAsync<string>("SELECT snapshot::text FROM contract.contract_version WHERE contract_id=@id AND revision=1", new { id });
            Assert.Contains("racing.pdf", snapshot);
        }
        await Approve(type, id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        Assert.True(await ScalarAsync<bool>("SELECT locked FROM shared.attachment WHERE id=@id", new { id = (await upload).Id }));
        // Reuse the old tracked DRAFT entity: the policy must refresh after taking the lock.
        var error = await Assert.ThrowsAsync<DomainException>(() => uploadService.UploadAsync(type, id, file));
        Assert.Equal(type == "CONTRACT" ? ContractErrorCode.CTR_NOT_EDITABLE : AddendumErrorCode.ADD_NOT_EDITABLE, error.Code);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM shared.attachment WHERE entity_type=@type AND entity_id=@id", new { type, id }));
    }

    private async Task WaitForDocumentLock(string table)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (await CountAsync("SELECT count(*) FROM pg_stat_activity WHERE datname=current_database() AND wait_event_type='Lock' AND query LIKE @query",
            new { query = $"%SELECT id FROM contract.{table} WHERE id=%" }) == 0)
            await Task.Delay(20, timeout.Token);
    }

    private sealed class GatedStorage(TaskCompletionSource entered, TaskCompletionSource release) : IObjectStorage
    {
        public async Task PutAsync(string key, Stream content, long size, string contentType, CancellationToken ct)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            await content.CopyToAsync(Stream.Null, ct);
        }

        public Task DeleteAsync(string key) => Task.CompletedTask;
        public Task<Uri> PresignedGetAsync(string key, TimeSpan ttl) => throw new NotSupportedException();
        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
    }

    private static DefaultAttachmentService AttachmentService(IServiceProvider services, IObjectStorage storage)
    {
        var users = Substitute.For<ICurrentUserProvider>();
        var actor = Actor();
        users.Current().Returns(actor);
        var access = services.GetRequiredService<ContractAccess>();
        return new DefaultAttachmentService(services.GetRequiredService<DbSession>(), services.GetRequiredService<ITransactionRunner>(),
            storage, users, services.GetRequiredService<IBusinessClock>(),
            [new ContractAttachmentPolicy(access, users), new AddendumAttachmentPolicy(access, users)]);
    }

    private static ICurrentUser Actor()
    {
        var actor = Substitute.For<ICurrentUser>();
        actor.Id.Returns(SeedUser.SALES01.Id);
        actor.DepartmentId.Returns(SeedUser.DEPT_KD);
        actor.Roles.Returns(new HashSet<string> { "SALES" });
        actor.Permissions.Returns(new HashSet<string> { "Contract.Read", "Contract.Update", "Addendum.Create" });
        return actor;
    }

    private static HttpRequestMessage AttachmentUpload(string type, Guid id)
    {
        var file = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        file.Headers.ContentType = new("application/pdf");
        var form = new MultipartFormDataContent
        {
            { new StringContent(type), "entityType" }, { new StringContent(id.ToString()), "entityId" }, { file, "file", "contract.pdf" }
        };
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/attachments") { Content = form };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }
}