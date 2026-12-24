using System.Security.Cryptography;
using System.Text;
using Xunit;

public sealed class StripeTestProviderTests
{
    [Fact]
    public void TestModeRequiresSignedWebhookAndRejectsLiveKey()
    {
        const string keyName = "STRIPE_TEST_SECRET_KEY";
        const string secretName = "STRIPE_TEST_WEBHOOK_SECRET";
        const string baseName = "STRIPE_RETURN_BASE_URL";
        var previous = new[] { keyName, secretName, baseName }
            .Select(Environment.GetEnvironmentVariable).ToArray();
        try
        {
            Environment.SetEnvironmentVariable(keyName, "sk_test_synthetic_unit_test");
            Environment.SetEnvironmentVariable(secretName, "whsec_synthetic_unit_test");
            Environment.SetEnvironmentVariable(baseName, "http://127.0.0.1:8080");
            var provider = new StripeTestProvider();
            Assert.True(provider.Enabled);
            const string body = "{\"id\":\"evt_test\"}";
            var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes("whsec_synthetic_unit_test"),
                Encoding.UTF8.GetBytes($"{stamp}.{body}"));
            var signature = $"t={stamp},v1={Convert.ToHexStringLower(hash)}";
            Assert.True(provider.VerifyWebhook(body, signature));
            Assert.False(provider.VerifyWebhook(body + " ", signature));
            Assert.False(provider.VerifyWebhook(body, "t=0,v1=00"));

            Environment.SetEnvironmentVariable(keyName, "sk_live_not_allowed");
            Assert.Throws<InvalidOperationException>(() => new StripeTestProvider());
        }
        finally
        {
            Environment.SetEnvironmentVariable(keyName, previous[0]);
            Environment.SetEnvironmentVariable(secretName, previous[1]);
            Environment.SetEnvironmentVariable(baseName, previous[2]);
        }
    }
}
