namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class SimulacrumChatExceptionTests
{
    [TestMethod]
    public void ModelConstructors_PreserveMetadataAndOptionalDiagnostics()
    {
        ModelInfo model = new("exact-model-id") { Publisher = ModelPublishers.OpenAI };
        InvalidOperationException cause = new("underlying failure");
        SimulacrumChatException minimal = new(model);
        SimulacrumChatException withMessage = new(model, "chat failed");
        SimulacrumChatException withCause = new(model, "chat failed", cause);
        SimulacrumChatException withProvider = new(model, "chat failed", cause, Provider.Azure);

        foreach (SimulacrumChatException error in new[] { minimal, withMessage, withCause, withProvider })
        {
            Assert.AreSame(model, error.Model);
            Assert.AreEqual(model.Id, error.ModelId);
            Assert.IsNull(error.ProviderUri);
        }

        Assert.IsNull(minimal.Provider);
        Assert.IsNull(minimal.InnerException);
        Assert.AreEqual("chat failed", withMessage.Message);
        Assert.IsNull(withMessage.InnerException);
        Assert.IsNull(withCause.Provider);
        Assert.AreSame(cause, withCause.InnerException);
        Assert.AreEqual(Provider.Azure, withProvider.Provider);
        Assert.AreEqual("chat failed", withProvider.Message);
        Assert.AreSame(cause, withProvider.InnerException);
    }

    [TestMethod]
    public void IdConstructor_PreservesExactRequestIdentityAndDiagnostics()
    {
        const string modelId = " deployments/Case-Sensitive-ID ";
        Uri endpoint = new("https://host.invalid/v1/");
        ModelInfo descriptor = new("catalog-id");
        Exception cause = new InvalidOperationException("underlying failure");
        SimulacrumChatException error = new(modelId, "chat failed", cause, Provider.Azure, endpoint, descriptor);

        Assert.AreEqual(typeof(Exception), typeof(SimulacrumChatException).BaseType);
        Assert.AreEqual(modelId, error.ModelId);
        Assert.AreSame(descriptor, error.Model);
        Assert.AreEqual(Provider.Azure, error.Provider);
        Assert.AreEqual(endpoint, error.ProviderUri);
        Assert.AreEqual("chat failed", error.Message);
        Assert.AreSame(cause, error.InnerException);

        SimulacrumChatException withoutMetadata = new(modelId, null);
        Assert.AreEqual(modelId, withoutMetadata.ModelId);
        Assert.IsNull(withoutMetadata.Model);
        Assert.IsNull(withoutMetadata.Provider);
        Assert.IsNull(withoutMetadata.ProviderUri);
        Assert.IsNull(withoutMetadata.InnerException);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t\r\n")]
    public void IdConstructor_RejectsMissingOrBlankModelId(string? modelId)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => new SimulacrumChatException(modelId!, "chat failed"));
        Assert.AreEqual("modelId", error.ParamName);
    }
}
