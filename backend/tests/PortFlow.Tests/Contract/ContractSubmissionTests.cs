using PortFlow.Contract.Application;
using PortFlow.Shared.Domain;
namespace PortFlow.Tests.Contract;

public sealed class ContractSubmissionTests
{
    [Fact]
    public void RequiredAttachmentCannotBeBypassedByCompleteFields()
    {
        var config = new ResolvedSubmission(false, false, new(true, ["serviceTerms"]));
        Assert.Throws<DomainException>(() => ContractSubmissionPolicy.Validate(config, 0, new Dictionary<string, bool> { { "serviceTerms", true } }));
        ContractSubmissionPolicy.Validate(config, 1, new Dictionary<string, bool> { { "serviceTerms", true } });
    }
    [Fact]
    public void UnknownConfigurationAndMissingContentAreRejected()
    {
        var invalid = new ResolvedSubmission(false, false, new(false, ["unknown"]));
        var missing = new ResolvedSubmission(false, false, new(false, ["serviceTerms"]));
        Assert.Equal("CTR_INVALID_STATE", Assert.Throws<DomainException>(() => ContractSubmissionPolicy.Validate(invalid, 1, new Dictionary<string, bool>())).Code.Code);
        Assert.Equal("CTR_REQUIRED_CONTENT_MISSING", Assert.Throws<DomainException>(() => ContractSubmissionPolicy.Validate(missing, 1, new Dictionary<string, bool> { { "serviceTerms", false } })).Code.Code);
    }
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyConfiguredFieldIsControlledConfigurationError(string? field)
    {
        var config = new ResolvedSubmission(false, false, new(false, [field!]));
        Assert.Equal("CTR_INVALID_STATE", Assert.Throws<DomainException>(() => ContractSubmissionPolicy.Validate(config, 1, new Dictionary<string, bool>())).Code.Code);
    }

}