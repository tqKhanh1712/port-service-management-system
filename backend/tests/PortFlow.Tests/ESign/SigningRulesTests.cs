using System.Net;
using NodaTime;
using PortFlow.ESign.Domain;
using PortFlow.ESign.Infrastructure;
using PortFlow.Shared.Domain;

namespace PortFlow.Tests.ESign;

public class SigningRulesTests
{
    [Theory]
    [InlineData("IN_PROGRESS","SIGNED",true)]
    [InlineData("IN_PROGRESS","FAILED",true)]
    [InlineData("IN_PROGRESS","IN_PROGRESS",false)]
    [InlineData("SIGNED","FAILED",false)]
    [InlineData("SIGNED","IN_PROGRESS",false)]
    [InlineData("CANCELLED","SIGNED",false)]
    [InlineData("EXPIRED","SIGNED",false)]
    public void Terminal_states_and_stale_updates_are_immutable(string from,string to,bool expected)=>Assert.Equal(expected,SigningRules.CanApply(from,to));
    [Theory][InlineData(1,10)][InlineData(2,20)][InlineData(5,160)][InlineData(20,600)]
    public void Retry_delay_is_exponential_and_capped(int attempt,int seconds)=>Assert.Equal(TimeSpan.FromSeconds(seconds),SigningRules.Backoff(attempt,TimeSpan.FromSeconds(10),TimeSpan.FromMinutes(10)));
    [Fact]public void Sending_cannot_be_cancelled_and_only_manual_retry_is_retryable(){Assert.Throws<DomainException>(()=>SigningRules.RequireCancel("SENDING"));Assert.Throws<DomainException>(()=>SigningRules.RequireRetry("IN_PROGRESS"));SigningRules.RequireRetry("PENDING_MANUAL_RETRY");}
    [Fact]public void Declined_is_failure()=>Assert.Equal("FAILED",SigningRules.ProviderStatus("DECLINED"));
    private const string Secret="unit-test-esign-webhook-secret-32-characters";
    private static readonly Instant Now=Instant.FromUtc(2026,11,10,10,0);
    [Fact]public void Hmac_covers_exact_bytes_and_timestamp(){
        byte[] body="{\"status\":\"SIGNED\"}"u8.ToArray();var ts=Now.ToUnixTimeSeconds().ToString();var signature=WebhookSignature.Sign(Secret,ts,body);
        WebhookSignature.Verify(Secret,ts,signature,body,Now);
        Assert.Throws<DomainException>(()=>WebhookSignature.Verify(Secret,ts,signature,[..body,32],Now));
        Assert.Throws<DomainException>(()=>WebhookSignature.Verify(Secret,ts,"v1="+new string('z',64),body,Now));
    }
    [Fact]public void Correct_signature_with_old_timestamp_is_rejected(){
        var ts=(Now-Duration.FromMinutes(10)).ToUnixTimeSeconds().ToString();var body="{}"u8.ToArray();
        var ex=Assert.Throws<DomainException>(()=>WebhookSignature.Verify(Secret,ts,WebhookSignature.Sign(Secret,ts,body),body,Now));Assert.Equal("SIG_WEBHOOK_TIMESTAMP_SKEW",ex.Code.Code);
    }
    [Fact]public void Extreme_timestamp_does_not_overflow(){var ts=long.MaxValue.ToString();var body="{}"u8.ToArray();Assert.Throws<DomainException>(()=>WebhookSignature.Verify(Secret,ts,WebhookSignature.Sign(Secret,ts,body),body,Now));}
}
