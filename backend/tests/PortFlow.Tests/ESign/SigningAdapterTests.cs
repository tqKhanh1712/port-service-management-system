using System.Net;
using Microsoft.Extensions.Options;
using NSubstitute;
using PortFlow.ESign.Api;
using PortFlow.ESign.Application;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Domain;

namespace PortFlow.Tests.ESign;

public class SigningAdapterTests
{
    [Fact]
    public void Pdf_only_renderer_does_not_require_a_signing_handler_or_enable_signing()
    {
        var handler = Substitute.For<ISignableDocumentHandler>();
        handler.DocumentType.Returns("CONTRACT");
        var contract = Substitute.For<IDocumentRenderer>();
        contract.DocumentType.Returns("CONTRACT");
        var addendum = Substitute.For<IDocumentRenderer>();
        addendum.DocumentType.Returns("ADDENDUM");
        var registry = new SigningHandlers([handler], [contract, addendum]);

        registry.Validate(["CONTRACT"]);
        Assert.Same(contract, registry.Renderer("CONTRACT"));
        Assert.Equal("SIG_DOCUMENT_TYPE_UNSUPPORTED", Assert.Throws<DomainException>(() => registry.Get("ADDENDUM")).Code.Code);
        Assert.Throws<InvalidOperationException>(() => registry.Validate(["CONTRACT", "ADDENDUM"]));
    }

    [Fact] public void Missing_configured_handler_fails_startup_even_when_other_handlers_match()
    {
        var handler=Substitute.For<ISignableDocumentHandler>();handler.DocumentType.Returns("CONTRACT");
        var renderer=Substitute.For<IDocumentRenderer>();renderer.DocumentType.Returns("CONTRACT");
        var registry=new SigningHandlers([handler],[renderer]);
        Assert.Throws<InvalidOperationException>(()=>registry.Validate(["CONTRACT","PAYMENT_SHEET"]));
        registry.Validate(["CONTRACT"]);
        Assert.Throws<InvalidOperationException>(()=>new SigningHandlers([handler],[]).Validate());
    }
    [Theory]
    [InlineData("http://attacker.test/envelopes/file.pdf")]
    [InlineData("http://localhost:9000/envelopes/file.pdf")]
    [InlineData("http://user@localhost:8090/envelopes/file.pdf")]
    [InlineData("http://localhost:8090/admin/config")]
    public async Task Signed_pdf_download_rejects_untrusted_origin_before_http(string url)
    {
        using var transport=new RecordingTransport();using var http=new HttpClient(transport);
        var provider=new SimulatorProvider(http,Options.Create(new SigningOptions()));
        var error=await Assert.ThrowsAsync<DomainException>(()=>provider.DownloadAsync(new(url,new string('a',64)),default));
        Assert.Equal("SIG_DOWNLOAD_URL_REJECTED",error.Code.Code);Assert.Equal(0,transport.Requests);
    }
    [Fact] public async Task Sending_retry_uses_the_same_external_reference_and_idempotency_key()
    {
        using var transport=new RecordingTransport();using var http=new HttpClient(transport);
        var provider=new SimulatorProvider(http,Options.Create(new SigningOptions()));
        var row=new SigningRow{Id=Guid.NewGuid(),FileSha256=new string('a',64),Attempt=1};
        await provider.SendAsync(row,[],"%PDF-"u8.ToArray(),default);row.Attempt=2;
        await provider.SendAsync(row,[],"%PDF-"u8.ToArray(),default);
        Assert.Equal([row.Id.ToString(),row.Id.ToString()],transport.Keys);
        Assert.Equal(transport.Bodies[0],transport.Bodies[1]);
    }
    private sealed class RecordingTransport : HttpMessageHandler
    {
        public int Requests {get;private set;}
        public List<string> Keys {get;}=[];
        public List<string> Bodies {get;}=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Requests++;Keys.Add(request.Headers.GetValues("Idempotency-Key").Single());
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new(HttpStatusCode.Created){Content=new StringContent("{\"envelopeId\":\"same-envelope\"}",System.Text.Encoding.UTF8,"application/json")};
        }
    }
}
