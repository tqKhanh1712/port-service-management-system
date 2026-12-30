using System.Text.Json;
using NodaTime;
using PortFlow.Contract.Domain;
using PortFlow.Contract.Infrastructure;
using PortFlow.Shared.Config;
using PortFlow.Shared.Domain;
using Microsoft.EntityFrameworkCore;
using ContractEntity = PortFlow.Contract.Domain.Contract;

namespace PortFlow.Tests.Contract;
public sealed class ContractDomainTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 10, 23, 0, 0);
    private static readonly LocalDate Today = new(2026, 10, 23);
    private static readonly Guid Actor = Guid.NewGuid();
    public static ContractDraft Draft(LocalDate? from = null, LocalDate? to = null) => new(Guid.NewGuid(), "Hợp đồng", from ?? Today.PlusDays(-5), to ?? Today.PlusDays(365), 300000000, "VND", new(30, "BANK_TRANSFER", null), "Dịch vụ cảng", [new("STO-CONT-DAY", true)]);
    public static ContractEntity Create(ContractDraft? draft = null) => ContractEntity.CreateDraft(Guid.NewGuid(), "HD-2026-0001", draft ?? Draft(), Guid.NewGuid(), false, Actor, Now);
    private static ContractEntity At(ContractStatus status)
    {
        var c = Create();
        if (status == ContractStatus.DRAFT)
            return c;
        c.Submit(Actor, Now);
        if (status == ContractStatus.SUBMITTED)
            return c;
        c.MarkUnderReview(Now);
        switch (status)
        {
            case ContractStatus.UNDER_REVIEW:
                break;
            case ContractStatus.REVISION_REQUESTED:
                c.MarkRevisionRequested(Now);
                break;
            case ContractStatus.REJECTED:
                c.MarkRejected(Now);
                break;
            case ContractStatus.CANCELLED:
                c.Cancel("Không tiếp tục", Actor, Now);
                break;
            default:
                c.MarkApproved(false, Now);
                if (status is ContractStatus.ACTIVE or ContractStatus.EXPIRED)
                    c.Activate(Today, Now);
                if (status == ContractStatus.EXPIRED)
                    c.Expire(Today.PlusYears(2), Now);
                break;
        }

        return c;
    }

    public static IEnumerable<object[]> AllStates() => Enum.GetValues<ContractStatus>().Select(s => new object[] { s });
    [Theory, MemberData(nameof(AllStates))]
    public void UpdateOnlyEditable(ContractStatus s)
    {
        var c = At(s);
        if (s.Editable())
        {
            c.Update(c.ToDraft()with { Title = "Mới" }, Actor, Now);
            Assert.Equal("Mới", c.Title);
        }
        else
            Assert.Equal(ContractErrorCode.CTR_NOT_EDITABLE, Assert.Throws<DomainException>(() => c.Update(c.ToDraft(), Actor, Now)).Code);
    }

    [Theory, MemberData(nameof(AllStates))]
    public void SubmitOnlyEditable(ContractStatus s)
    {
        var c = At(s);
        if (s.Editable())
        {
            c.Submit(Actor, Now);
            Assert.Equal(ContractStatus.SUBMITTED, c.Status);
        }
        else
            Assert.Throws<DomainException>(() => c.Submit(Actor, Now));
    }

    [Theory, MemberData(nameof(AllStates))]
    public void ApprovalOnlyInReview(ContractStatus s)
    {
        var c = At(s);
        if (s is ContractStatus.SUBMITTED or ContractStatus.UNDER_REVIEW)
        {
            c.MarkApproved(false, Now);
            Assert.Equal(ContractStatus.APPROVED, c.Status);
        }
        else
            Assert.Throws<DomainException>(() => c.MarkApproved(false, Now));
    }

    [Theory, MemberData(nameof(AllStates))]
    public void CloneOnlyTerminal(ContractStatus s)
    {
        var c = At(s);
        if (s is ContractStatus.REJECTED or ContractStatus.CANCELLED or ContractStatus.EXPIRED)
        {
            var copy = c.CloneAsNewDraft(Guid.NewGuid(), "NEW", Guid.NewGuid(), Actor, Now);
            Assert.Equal(c.Id, copy.SupersedesContractId);
            Assert.Equal(ContractStatus.DRAFT, copy.Status);
            Assert.Equal(0, copy.Revision);
        }
        else
            Assert.Throws<DomainException>(() => c.CloneAsNewDraft(Guid.NewGuid(), "NEW", Guid.NewGuid(), Actor, Now));
    }

    [Fact]
    public void ActivationWaitsForDateAndSignature()
    {
        var c = Create(Draft(Today.PlusDays(1)));
        c.Submit(Actor, Now);
        c.MarkApproved(true, Now);
        Assert.False(c.CanActivate(Today));
        Assert.False(c.CanActivate(Today.PlusDays(1)));
        c.MarkSigned(Now);
        Assert.True(c.CanActivate(Today.PlusDays(1)));
        c.Activate(Today.PlusDays(1), Now);
        Assert.Equal(ContractStatus.ACTIVE, c.Status);
    }

    [Fact]
    public void DeleteAndCancelGuards()
    {
        var c = Create();
        c.EnsureDeletable();
        c.Submit(Actor, Now);
        Assert.Throws<DomainException>(c.EnsureDeletable);
        c.MarkApproved(false, Now);
        c.Activate(Today, Now);
        Assert.Throws<DomainException>(() => c.Cancel("ngắn", Actor, Now));
        c.Cancel("Khách hàng chấm dứt hợp tác", Actor, Now);
        Assert.Equal(ContractStatus.CANCELLED, c.Status);
    }

    [Fact]
    public void CriticalTermsRequireAddendum()
    {
        var c = At(ContractStatus.ACTIVE);
        c.PatchTitle("Tên mới", Actor, Now);
        Assert.Throws<DomainException>(() => c.Update(c.ToDraft()with { Value = 1 }, Actor, Now));
    }

    [Theory, InlineData(90, true), InlineData(91, false)]
    public void ExtensionBeforeExpiry(int days, bool allowed)
    {
        var c = Create(Draft(to: Today.PlusDays(days)));
        c.Submit(Actor, Now);
        c.MarkApproved(false, Now);
        c.Activate(Today, Now);
        var error = Record.Exception(() => c.EnsureCanAddAddendum(AddendumType.EXTENSION, Today, Today, ExtensionPolicy.Default));
        Assert.Equal(allowed, error is null);
    }

    [Theory, InlineData(30, true), InlineData(31, false)]
    public void ExtensionAfterExpiry(int days, bool allowed)
    {
        var c = Create(Draft(Today.PlusDays(-100), Today.PlusDays(-days)));
        c.Submit(Actor, Now);
        c.MarkApproved(false, Now);
        c.Activate(Today.PlusDays(-100), Now);
        c.Expire(Today, Now);
        var error = Record.Exception(() => c.EnsureCanAddAddendum(AddendumType.EXTENSION, Today, Today, ExtensionPolicy.Default));
        Assert.Equal(allowed, error is null);
        if (allowed)
        {
            Assert.True(c.ApplyExtension(Today.PlusYears(1), Today, Now));
            Assert.Equal(ContractStatus.ACTIVE, c.Status);
        }
    }

    [Fact]
    public void SubmitValidation()
    {
        var c = Create();
        ContractSubmitValidator.Validate(c, true, 0, new HashSet<string>());
        Assert.Throws<DomainException>(() => ContractSubmitValidator.Validate(c, false, 1, new HashSet<string>()));
        Assert.Throws<DomainException>(() => ContractSubmitValidator.Validate(c, true, 1, new HashSet<string> { "UNKNOWN" }));
        var empty = Create(Draft()with { Services = [] });
        Assert.Throws<DomainException>(() => ContractSubmitValidator.Validate(empty, true, 1, new HashSet<string>()));
        var noContent = Create(Draft()with { ServiceTerms = null });
        Assert.Throws<DomainException>(() => ContractSubmitValidator.Validate(noContent, true, 0, new HashSet<string>()));
    }

    [Fact]
    public void ServiceUpdatePreservesIdentity()
    {
        var c = Create();
        var id = c.Services[0].Id;
        c.Update(c.ToDraft()with { Services = [new("STO-CONT-DAY", false)] }, Actor, Now);
        Assert.Equal(id, c.Services[0].Id);
        Assert.False(c.Services[0].Mandatory);
    }

    [Fact]
    public void AddendumStateMachineAndServiceDates()
    {
        var c = At(ContractStatus.ACTIVE);
        var changes = new ServiceAddition([new("REEFER_PLUGIN", false)]);
        var a = Addendum.CreateDraft(Guid.NewGuid(), c, 2, Today, changes, Actor, Now);
        Assert.EndsWith("/PL-02", a.Number);
        a.Submit(Actor, Now);
        a.MarkUnderReview(Now);
        a.MarkRevisionRequested(Now);
        a.Update(Today, changes, Actor, Now);
        a.Submit(Actor, Now);
        Assert.Equal(2, a.Revision);
        a.MarkUnderReview(Now);
        a.MarkApproved(Now);
        Assert.True(a.IsDue(Today));
        c.AddServices(changes.Services!, Today, a.Id, Now);
        Assert.False(c.Services.Single(s => s.ServiceCode == "REEFER_PLUGIN").AppliesOn(Today.PlusDays(-1)));
        a.MarkApplied(Now);
        Assert.Throws<DomainException>(() => a.Cancel(null, Actor, Now));
    }

    [Theory, InlineData("EXTENSION", "{\"newEffectiveTo\":\"2027-12-31\"}"), InlineData("PAYMENT_TERMS", "{\"paymentDays\":45,\"method\":\"BANK_TRANSFER\",\"note\":null}"), InlineData("SERVICE_ADDITION", "{\"services\":[{\"serviceCode\":\"REEFER_PLUGIN\",\"mandatory\":false}]}"), InlineData("PRICE_CHANGE", "{\"lines\":[{\"serviceCode\":\"STO-CONT-DAY\",\"unitPrice\":80000,\"currency\":\"VND\"}]}")]
    public void ChangesRoundTrip(string type, string json)
    {
        var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
        var value = AddendumChangesJson.FromRequest(Enum.Parse<AddendumType>(type), raw);
        var written = AddendumChangesJson.Write(value);
        Assert.Equal(type, JsonDocument.Parse(written).RootElement.GetProperty("type").GetString());
        Assert.Equal(value.Type, AddendumChangesJson.Read(written).Type);
        raw["unknown"] = JsonSerializer.SerializeToElement(1);
        Assert.Throws<DomainException>(() => AddendumChangesJson.FromRequest(value.Type, raw));
    }

    [Fact]
    public void DiffFieldsServicesAndAttachments()
    {
        var c = Create();
        var before = JsonSerializer.Serialize(c.Snapshot(["a.pdf"]), JsonConfig.Options);
        c.Update(c.ToDraft()with { PaymentTerms = new(45, "BANK_TRANSFER", null), Services = [new("STO-CONT-DAY", false)] }, Actor, Now);
        var after = JsonSerializer.Serialize(c.Snapshot(["b.pdf"]), JsonConfig.Options);
        var diff = ContractDiffService.Diff(before, after);
        Assert.Contains(diff, d => d.Path == "paymentTerms.paymentDays");
        Assert.Contains(diff, d => d.Path == "services[STO-CONT-DAY].mandatory");
        Assert.Equal("b.pdf", Assert.Single(diff.Single(d => d.Path == "attachments").Added!));
    }

    [Fact]
    public void EfModelMatchesFlywayAndQueriesTranslate()
    {
        var options = new DbContextOptionsBuilder<ContractDbContext>().UseNpgsql("Host=localhost;Database=unused", o => o.UseNodaTime()).UseSnakeCaseNamingConvention().Options;
        using var db = new ContractDbContext(options);
        var entity = db.Model.FindEntityType(typeof(ContractEntity))!;
        Assert.True(entity.FindProperty("Version")!.IsConcurrencyToken);
        Assert.Equal("contract", entity.GetSchema());
        Assert.Contains("requires_esign", db.Contracts.Where(c => c.RequiresESign && c.EffectiveFrom <= Today).ToQueryString());
        Assert.Equal("jsonb", db.Model.FindEntityType(typeof(Addendum))!.FindProperty("ChangesJson")!.GetColumnType());
    }

    [Fact]
    public void ChangesReadPostgresJsonbOrder()
    {
        var changes = AddendumChangesJson.Read("""{"note":null,"method":"BANK_TRANSFER","paymentDays":45,"type":"PAYMENT_TERMS"}""");
        Assert.Equal(45, Assert.IsType<PaymentTermsChange>(changes).PaymentDays);
    }
}
