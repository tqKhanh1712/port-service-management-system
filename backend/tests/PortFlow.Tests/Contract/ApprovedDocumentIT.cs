using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

using Npgsql;

using NSubstitute;

using PortFlow.Contract.Application;
using PortFlow.Contract.Infrastructure;
using PortFlow.Contract.Infrastructure.Pdf;
using PortFlow.ESign.Api;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using PortFlow.Tests.Support.Security;
using PortFlow.Workflow.Api;
using PortFlow.Workflow.Application;
using PortFlow.Workflow.Domain.Runtime;

namespace PortFlow.Tests.Contract;

public sealed partial class ContractFlowIT
{
    [Fact]
    public async Task DraftPreviewChangesAndOriginalIsFrozenAtApprovedRevision()
    {
        var customer = await Customer();
        var id = await Create(customer);
        var first = await Pdf("CONTRACT", id);
        Assert.True(first.Draft);
        await Expect(await Send(SeedUser.SALES01, HttpMethod.Put, $"/api/v1/contracts/{id}",
            ContractJson(customer, Today.PlusDays(-5), Today.PlusDays(365), 45)), HttpStatusCode.OK);
        Assert.NotEqual(first.Content, (await Pdf("CONTRACT", id)).Content);
        await Expect(await ClientAs(SeedUser.SALES01).SendAsync(AttachmentUpload("CONTRACT", id)), HttpStatusCode.Created);
        await Submit(id);
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@id", new { id });
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'", new { instance });
        await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post,
            $"/api/v1/workflow-instances/{instance}/steps/{step}/request-revision", "{\"comment\":\"Revise\"}"), HttpStatusCode.OK);
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var original = await Pdf("CONTRACT", id);
        Assert.False(original.Draft);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id AND revision=2", new { id }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id AND revision=1", new { id }));
        var snapshot = await AssertArtifact("CONTRACT", id, original);
        Assert.Single(snapshot.GetProperty("attachments").EnumerateArray());
        Assert.Equal(64, snapshot.GetProperty("attachments")[0].GetProperty("sha256").GetString()!.Length);
    }

    [Fact]
    public async Task ContractOriginalSurvivesMetadataCustomerCatalogCompanyAndTermsChanges()
    {
        var customer = await Customer();
        var id = await Active(customer);
        var original = await Pdf("CONTRACT", id);
        var config = Fixture.App.Services.GetRequiredService<IConfiguration>();
        var oldCompany = config["Portflow:Company:Name"];
        var serviceName = await ScalarAsync<string>("SELECT name FROM pricing.service WHERE code='STO-CONT-DAY'");
        try
        {
            config["Portflow:Company:Name"] = "Changed company after approval";
            await ExecuteAsync("UPDATE customer.customer SET name='Changed customer',address='Changed address',representative='{\"fullName\":\"Changed representative\"}'::jsonb WHERE id=@customer", new { customer });
            await ExecuteAsync("UPDATE pricing.service SET name='Changed service' WHERE code='STO-CONT-DAY'");
            await Expect(await Send(SeedUser.SALES01, HttpMethod.Patch, $"/api/v1/contracts/{id}/metadata", "{\"title\":\"Changed title\"}"), HttpStatusCode.OK);
            var a = await Addendum(id, "PAYMENT_TERMS", Today, new { paymentDays = 60, method = "BANK_TRANSFER" });
            await SubmitAddendum(a);
            await Approve("ADDENDUM", a, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
            Assert.Equal(60, (await Get(id)).GetProperty("paymentTerms").GetProperty("paymentDays").GetInt32());
            Assert.Equal(original.Content, (await Pdf("CONTRACT", id)).Content);
            Assert.Equal(original.Sha256, (await Pdf("CONTRACT", id)).Sha256);
            await AssertArtifact("CONTRACT", id, original);
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            var final = await scope.ServiceProvider.GetServices<IDocumentRenderer>().Single(r => r.DocumentType == "CONTRACT").RenderAsync(id);
            Assert.Equal(original.Content, final.Content);
        }
        finally
        {
            config["Portflow:Company:Name"] = oldCompany;
            await ExecuteAsync("UPDATE pricing.service SET name=@serviceName WHERE code='STO-CONT-DAY'", new { serviceName });
        }
    }

    [Theory]
    [InlineData("EXTENSION")]
    [InlineData("PAYMENT_TERMS")]
    [InlineData("PRICE_CHANGE")]
    [InlineData("SERVICE_ADDITION")]
    public async Task AddendumOriginalCapturesBeforeApplyAndNeverChanges(string type)
    {
        var customer = await Customer();
        var oldEnd = Today.PlusDays(20);
        var newEnd = Today.PlusYears(1);
        var parent = await Active(customer, oldEnd);
        object changes = type switch
        {
            "EXTENSION" => new { newEffectiveTo = Iso(newEnd) },
            "PAYMENT_TERMS" => new { paymentDays = 45, method = "BANK_TRANSFER" },
            "PRICE_CHANGE" => new { lines = new[] { new { serviceCode = "STO-CONT-DAY", unitPrice = 80000, currency = "VND" } } },
            _ => new { services = new[] { new { serviceCode = "REEFER_PLUGIN", mandatory = false } } }
        };
        var id = await Addendum(parent, type, Today, changes);
        await Expect(await ClientAs(SeedUser.SALES01).SendAsync(AttachmentUpload("ADDENDUM", id)), HttpStatusCode.Created);
        await SubmitAddendum(id);
        await Approve("ADDENDUM", id, type == "EXTENSION" ? [SeedUser.SALESMGR, SeedUser.DIRECTOR] :
            [SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR]);
        Assert.Equal("APPLIED", await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@id", new { id }));
        var original = await Pdf("ADDENDUM", id);
        var snapshot = await AssertArtifact("ADDENDUM", id, original);
        Assert.Single(snapshot.GetProperty("attachments").EnumerateArray());
        Assert.Equal(64, snapshot.GetProperty("attachments")[0].GetProperty("sha256").GetString()!.Length);
        if (type == "EXTENSION")
        {
            Assert.Equal(Iso(oldEnd), snapshot.GetProperty("addendum").GetProperty("oldEffectiveTo").GetString());
            Assert.Equal(Iso(newEnd), snapshot.GetProperty("addendum").GetProperty("newEffectiveTo").GetString());
            var text = snapshot.GetProperty("model").GetProperty("sections")[1].GetProperty("paragraphs")[0].GetString()!;
            Assert.Contains(oldEnd.ToString("dd/MM/yyyy", null), text);
            Assert.Contains(newEnd.ToString("dd/MM/yyyy", null), text);
            Assert.Equal(Iso(newEnd), (await Get(parent)).GetProperty("effectiveTo").GetString());
        }
        await Expect(await Send(SeedUser.SALES01, HttpMethod.Patch, $"/api/v1/contracts/{parent}/metadata", "{\"title\":\"New parent metadata\"}"), HttpStatusCode.OK);
        await ExecuteAsync("UPDATE customer.customer SET name='Changed after addendum' WHERE id=@customer", new { customer });
        var config = Fixture.App.Services.GetRequiredService<IConfiguration>();
        var oldCompany = config["Portflow:Company:Name"];
        var serviceCode = type == "SERVICE_ADDITION" ? "REEFER_PLUGIN" : "STO-CONT-DAY";
        var oldServiceName = await ScalarAsync<string>("SELECT name FROM pricing.service WHERE code=@serviceCode", new { serviceCode });
        try
        {
            config["Portflow:Company:Name"] = "New addendum company";
            await ExecuteAsync("UPDATE pricing.service SET name='Changed after addendum' WHERE code=@serviceCode", new { serviceCode });
            Assert.Equal(original.Content, (await Pdf("ADDENDUM", id)).Content);
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            Assert.Equal(original.Sha256, (await scope.ServiceProvider.GetServices<IDocumentRenderer>()
                .Single(r => r.DocumentType == "ADDENDUM").RenderAsync(id)).Sha256);
        }
        finally
        {
            config["Portflow:Company:Name"] = oldCompany;
            await ExecuteAsync("UPDATE pricing.service SET name=@oldServiceName WHERE code=@serviceCode", new { serviceCode, oldServiceName });
        }
    }

    [Fact]
    public async Task OriginalIsAvailableToESignBeforeSignatureCompletes()
    {
        await ExecuteAsync("UPDATE identity.document_type SET requires_esign=true WHERE code='CONTRACT'");
        var id = await Create(await Customer());
        await Submit(id);
        await Approve("CONTRACT", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var detail = await Get(id);
        Assert.Equal("APPROVED", detail.GetProperty("status").GetString());
        Assert.Equal("PENDING", detail.GetProperty("signingState").GetString());
        var original = await Pdf("CONTRACT", id);
        await AssertArtifact("CONTRACT", id, original);
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        Assert.Equal(original.Content, (await scope.ServiceProvider.GetServices<IDocumentRenderer>()
            .Single(r => r.DocumentType == "CONTRACT").RenderAsync(id)).Content);
    }

    [Fact]
    public async Task ApplyFailureAfterSavingOriginalRollsBackOriginalAndApproval()
    {
        var parent = await Active(await Customer());
        var id = await Addendum(parent, "PAYMENT_TERMS", Today, new { paymentDays = 45, method = "BANK_TRANSFER" });
        await Expect(await ClientAs(SeedUser.SALES01).SendAsync(AttachmentUpload("ADDENDUM", id)), HttpStatusCode.Created);
        await SubmitAddendum(id);
        await Approve("ADDENDUM", id, SeedUser.SALESMGR, SeedUser.LEGAL01);
        // Fail only the apply checkpoint INSERT, after the original PDF has been inserted in the same tx.
        await ExecuteAsync($"ALTER TABLE contract.contract_terms ADD CONSTRAINT test_apply_failure CHECK (source_addendum_id IS DISTINCT FROM '{id}')");
        var before = await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id", new { id = "%" + id + "%" });
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@id", new { id });
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'", new { instance });
        HttpResponseMessage failed;
        try { failed = await Send(SeedUser.DIRECTOR, HttpMethod.Post, $"/api/v1/workflow-instances/{instance}/steps/{step}/approve", "{}"); }
        finally { await ExecuteAsync("ALTER TABLE contract.contract_terms DROP CONSTRAINT test_apply_failure"); }
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal("SYS_DATA_INTEGRITY", await ErrorCodeAsync(failed));
        Assert.Equal("UNDER_REVIEW", await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@id", new { id }));
        Assert.Equal("RUNNING", await ScalarAsync<string>("SELECT status FROM workflow.workflow_instance WHERE id=@instance", new { instance }));
        Assert.Equal("PENDING", await ScalarAsync<string>("SELECT status FROM workflow.step_instance WHERE id=@step", new { step }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id", new { id }));
        Assert.False(await ScalarAsync<bool>("SELECT locked FROM shared.attachment WHERE entity_type='ADDENDUM' AND entity_id=@id", new { id }));
        Assert.Equal(before, await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id", new { id = "%" + id + "%" }));
        Assert.Equal(30, await ScalarAsync<int>("SELECT payment_days FROM contract.contract WHERE id=@parent", new { parent }));
    }

    [Theory]
    [InlineData("CANCELLED")]
    [InlineData("EXPIRED")]
    public async Task OriginalSurvivesContractCancellationOrExpiry(string state)
    {
        var id = await Active(await Customer());
        var original = await Pdf("CONTRACT", id);
        if (state == "CANCELLED")
            await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/contracts/{id}/cancel", "{\"reason\":\"Cancel after approval\"}"), HttpStatusCode.OK);
        else
        {
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PortFlow.Contract.Api.IContractLifecycleService>().ExpireAsync(id, Today.PlusDays(366));
        }
        Assert.Equal(original.Content, (await Pdf("CONTRACT", id)).Content);
        await AssertArtifact("CONTRACT", id, original);
    }

    [Fact]
    public async Task CancelledApprovedAddendumRetainsOriginalAndPdfPermissionChecks()
    {
        var parent = await Active(await Customer());
        var id = await Addendum(parent, "PAYMENT_TERMS", Today.PlusDays(1), new { paymentDays = 45, method = "BANK_TRANSFER" });
        await SubmitAddendum(id);
        await Approve("ADDENDUM", id, SeedUser.SALESMGR, SeedUser.LEGAL01, SeedUser.DIRECTOR);
        var original = await Pdf("ADDENDUM", id);
        await Expect(await Send(SeedUser.SALESMGR, HttpMethod.Post, $"/api/v1/contracts/{parent}/cancel", "{\"reason\":\"Cancel after approval\"}"), HttpStatusCode.OK);
        Assert.Equal(original.Content, (await Pdf("ADDENDUM", id)).Content);
        Assert.Equal("CANCELLED", await ScalarAsync<string>("SELECT status FROM contract.addendum WHERE id=@id", new { id }));
        Assert.Equal(HttpStatusCode.Forbidden, (await ClientAs(SeedUser.ADMIN).GetAsync($"/api/v1/addenda/{id}/pdf")).StatusCode);
        var outsiderId = Guid.NewGuid();
        var outsider = SeedUser.SALES01 with { Id = outsiderId, Username = "a2-" + outsiderId, Email = outsiderId + "@test.local", Department = "KT" };
        Assert.Equal(HttpStatusCode.NotFound, (await ClientAs(outsider).GetAsync($"/api/v1/addenda/{id}/pdf")).StatusCode);
    }

    [Theory]
    [InlineData("CONTRACT")]
    [InlineData("ADDENDUM")]
    public async Task LegacyApprovedWithoutArtifactDoesNotReconstruct(string type)
    {
        var id = type == "CONTRACT" ? await Create(await Customer()) :
            await Addendum(await Active(await Customer()), "PAYMENT_TERMS", Today, new { paymentDays = 45, method = "BANK_TRANSFER" });
        // Simulate a pre-A2 record, not a normal approval or backfill.
        var table = type == "CONTRACT" ? "contract" : "addendum";
        await ExecuteAsync($"UPDATE contract.{table} SET status='APPROVED',revision=1 WHERE id=@id", new { id });
        var path = type == "CONTRACT" ? $"/api/v1/contracts/{id}/pdf" : $"/api/v1/addenda/{id}/pdf";
        var response = await ClientAs(SeedUser.SALES01).GetAsync(path);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(type == "CONTRACT" ? "CTR_INVALID_STATE" : "ADD_INVALID_STATE", await ErrorCodeAsync(response));
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var renderer = scope.ServiceProvider.GetServices<IDocumentRenderer>().Single(r => r.DocumentType == type);
        await Assert.ThrowsAsync<DomainException>(() => renderer.RenderAsync(id));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id", new { id }));
    }

    [Theory]
    [InlineData("CONTRACT", false)]
    [InlineData("CONTRACT", true)]
    [InlineData("ADDENDUM", false)]
    [InlineData("ADDENDUM", true)]
    public async Task RenderOrStorageFailureRollsBackWorkflowDocumentArtifactAndEvents(string type, bool storageFailure)
    {
        var id = type == "CONTRACT" ? await Create(await Customer()) :
            await Addendum(await Active(await Customer()), "PAYMENT_TERMS", Today, new { paymentDays = 45, method = "BANK_TRANSFER" });
        await Expect(await ClientAs(SeedUser.SALES01).SendAsync(AttachmentUpload(type, id)), HttpStatusCode.Created);
        if (type == "CONTRACT") await Submit(id); else await SubmitAddendum(id);
        await Approve(type, id, SeedUser.SALESMGR, SeedUser.LEGAL01);
        var instance = await ScalarAsync<Guid>("SELECT id FROM workflow.workflow_instance WHERE document_id=@id", new { id });
        var step = await ScalarAsync<Guid>("SELECT id FROM workflow.step_instance WHERE instance_id=@instance AND status='PENDING'", new { instance });
        var before = await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id", new { id = "%" + id + "%" });
        if (storageFailure)
            await ExecuteAsync($"ALTER TABLE contract.approved_document ADD CONSTRAINT test_a2_storage_failure CHECK (document_id <> '{id}')");
        try
        {
            await using var scope = Fixture.App.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var writer = storageFailure ? sp.GetRequiredService<IPdfDocumentWriter>() : Substitute.For<IPdfDocumentWriter>();
            if (!storageFailure)
                writer.Write(Arg.Any<PdfDocumentModel>()).Returns(_ => throw new InvalidOperationException("Injected renderer failure"));
            var documents = ActivatorUtilities.CreateInstance<ContractDocumentService>(sp, writer);
            IApprovableDocumentHandler handler = type == "CONTRACT" ?
                ActivatorUtilities.CreateInstance<ContractApprovalHandler>(sp, documents) :
                ActivatorUtilities.CreateInstance<AddendumApprovalHandler>(sp, documents);
            var registry = new HandlerRegistry(sp.GetServices<IApprovableDocumentHandler>().Where(h => h.DocumentType != type).Append(handler));
            var engine = ActivatorUtilities.CreateInstance<WorkflowEngine>(sp, registry);
            Task Act() => engine.ActAsync(new(instance, step, SeedUser.DIRECTOR.Id, ActionType.APPROVE, null, null));
            if (storageFailure)
            {
                var error = await Assert.ThrowsAsync<DbUpdateException>(Act);
                Assert.Equal("test_a2_storage_failure", Assert.IsType<PostgresException>(error.InnerException).ConstraintName);
            }
            else
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(Act);
                Assert.Equal("Injected renderer failure", error.Message);
                writer.Received(1).Write(Arg.Any<PdfDocumentModel>());
            }
        }
        finally
        {
            if (storageFailure) await ExecuteAsync("ALTER TABLE contract.approved_document DROP CONSTRAINT test_a2_storage_failure");
        }
        var table = type == "CONTRACT" ? "contract" : "addendum";
        Assert.Equal("UNDER_REVIEW", await ScalarAsync<string>($"SELECT status FROM contract.{table} WHERE id=@id", new { id }));
        Assert.Equal("RUNNING", await ScalarAsync<string>("SELECT status FROM workflow.workflow_instance WHERE id=@instance", new { instance }));
        Assert.Equal("PENDING", await ScalarAsync<string>("SELECT status FROM workflow.step_instance WHERE id=@step", new { step }));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id", new { id }));
        Assert.False(await ScalarAsync<bool>("SELECT locked FROM shared.attachment WHERE entity_type=@type AND entity_id=@id", new { type, id }));
        Assert.Equal(before, await CountAsync("SELECT count(*) FROM shared.event_publication WHERE serialized_event LIKE @id", new { id = "%" + id + "%" }));
        if (type == "CONTRACT") Assert.Equal(0, await CountAsync("SELECT count(*) FROM contract.contract_terms WHERE contract_id=@id", new { id }));
        await Approve(type, id, SeedUser.DIRECTOR);
        await AssertArtifact(type, id, await Pdf(type, id));
        // A committed approval cannot be replayed into a new original.
        var repeated = await Send(SeedUser.DIRECTOR, HttpMethod.Post, $"/api/v1/workflow-instances/{instance}/steps/{step}/approve", "{}");
        Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id", new { id }));
    }

    [Fact]
    public async Task ApprovedArtifactCannotBeUpdatedDeletedOrDuplicated()
    {
        var id = await Active(await Customer());
        var update = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("UPDATE contract.approved_document SET file_name='changed.pdf' WHERE document_id=@id", new { id }));
        Assert.Equal("23514", update.SqlState);
        var delete = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("DELETE FROM contract.approved_document WHERE document_id=@id", new { id }));
        Assert.Equal("23514", delete.SqlState);
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("""
            INSERT INTO contract.approved_document
            SELECT @newId, document_type, document_id, revision, snapshot, snapshot_version, renderer_version,
                   pdf_bytes, sha256, file_name, content_type, approved_at
            FROM contract.approved_document WHERE document_id=@id
            """, new { id, newId = Guid.NewGuid() }));
        Assert.Equal("23505", duplicate.SqlState);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM contract.approved_document WHERE document_id=@id", new { id }));
    }

    private async Task<RenderedDocument> Pdf(string type, Guid id)
    {
        var path = type == "CONTRACT" ? $"/api/v1/contracts/{id}/pdf" : $"/api/v1/addenda/{id}/pdf";
        var response = await ClientAs(SeedUser.SALES01).GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = new RenderedDocument("original.pdf", "application/pdf", await response.Content.ReadAsByteArrayAsync(),
            response.Headers.GetValues("X-Document-Draft").Single() == "true");
        Assert.Equal(document.Sha256, response.Headers.GetValues("X-Document-Sha256").Single());
        return document;
    }

    private async Task<JsonElement> AssertArtifact(string type, Guid id, RenderedDocument document)
    {
        await using var scope = Fixture.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ContractDbContext>();
        var artifact = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(db.ApprovedDocuments,
            d => d.DocumentType == type && d.DocumentId == id);
        Assert.Equal(document.Content, artifact.PdfBytes);
        Assert.Equal(document.Sha256, artifact.Sha256);
        Assert.Equal(2, artifact.SnapshotVersion);
        var snapshot = JsonDocument.Parse(artifact.SnapshotJson).RootElement;
        Assert.Equal(type, snapshot.GetProperty("documentType").GetString());
        var model = JsonSerializer.Deserialize<PdfDocumentModel>(snapshot.GetProperty("model").GetRawText(), JsonConfig.Options)!;
        Assert.False(model.Draft);
        Assert.Equal(document.Content, scope.ServiceProvider.GetRequiredService<IPdfDocumentWriter>().Write(model));
        return snapshot;
    }
}