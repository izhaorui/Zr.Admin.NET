using System.Text.Json.Nodes;
using ZR.Infrastructure.AI;

namespace ZR.AiMcp.Tests.Configuration;

[TestClass]
public sealed class AiConfigMaskingTests
{
    [TestMethod]
    public void MaskValue_PreservesPrefixAndSuffixOnlyForLongKeys()
    {
        Assert.AreEqual("****", AiConfigMasking.MaskValue(new string('a', 24)));
        Assert.AreEqual("abcdefghijkl****2345", AiConfigMasking.MaskValue("abcdefghijklmnopqrst12345"));
        Assert.IsTrue(AiConfigMasking.IsMasked("abcdefghijkl****2345"));
        Assert.IsTrue(AiConfigMasking.IsMasked("****2345"));
        Assert.IsFalse(AiConfigMasking.IsMasked("abcdefghijklmnopqrst12345"));
    }

    [TestMethod]
    public void MergeMaskedSecrets_RestoresKeysByIdentityAfterReordering()
    {
        const string existing = """{"providers":[{"id":"a","apiKey":"aaaaaaaaaaaaaaaaaaaaaaaaa"},{"id":"b","apiKey":"bbbbbbbbbbbbbbbbbbbbbbbbb"}]}""";
        const string incoming = """{"providers":[{"id":"b","apiKey":"bbbbbbbbbbbb****bbbb"},{"id":"a","apiKey":"****aaaa"}]}""";

        var result = JsonNode.Parse(AiConfigMasking.MergeMaskedSecrets(incoming, existing))!;

        Assert.AreEqual("bbbbbbbbbbbbbbbbbbbbbbbbb", (string?)result["providers"]![0]!["apiKey"]);
        Assert.AreEqual("aaaaaaaaaaaaaaaaaaaaaaaaa", (string?)result["providers"]![1]!["apiKey"]);
        Assert.IsNull(AiConfigMasking.FindUnresolvedMask(result.ToJsonString()));
    }

    [TestMethod]
    public void MergeMaskedSecrets_LeavesNewIdentityUnresolved()
    {
        const string existing = """{"providers":[{"id":"a","apiKey":"secret"}]}""";
        const string incoming = """{"providers":[{"id":"b","apiKey":"****cret"}]}""";

        var result = AiConfigMasking.MergeMaskedSecrets(incoming, existing);

        Assert.AreEqual("providers[0].apiKey", AiConfigMasking.FindUnresolvedMask(result));
    }
}
