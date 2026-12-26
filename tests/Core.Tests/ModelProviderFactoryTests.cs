using System.Reflection;
using Simulacrum.AI.Providers.Anthropic;
using Simulacrum.AI.Providers.Azure;
using Simulacrum.AI.Providers.DeepSeek;
using Simulacrum.AI.Providers.Google;
using Simulacrum.AI.Providers.LLama;
using Simulacrum.AI.Providers.OpenAI;
using Simulacrum.AI.Providers.OpenRouter;

namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelProviderFactoryTests
{
    [TestMethod]
    [DataRow(Provider.OpenAI, typeof(OpenAIModelProvider))]
    [DataRow(Provider.Azure, typeof(AzureModelProvider))]
    [DataRow(Provider.Anthropic, typeof(AnthropicModelProvider))]
    [DataRow(Provider.Google, typeof(GoogleModelProvider))]
    [DataRow(Provider.DeepSeek, typeof(DeepSeekModelProvider))]
    [DataRow(Provider.LLama, typeof(LLamaModelProvider))]
    [DataRow(Provider.OpenRouter, typeof(OpenRouterModelProvider))]
    public void ExplicitFactory_RoutesEveryVendorWithoutDiscoveryOrNativeLoading(Provider type, Type implementation)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"simulacrum-provider-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(type,
                type == Provider.LLama ? directory : "test-key", new Uri("https://azure.invalid/"));
            Assert.AreEqual(implementation, provider.GetType());
            Assert.AreEqual(type, provider.Type);
            Assert.HasCount(0, provider.SupportedModels);
            Assert.HasCount(0, provider.SupportedEmbeddingModels);
            Assert.HasCount(0, provider.SupportedRerankingModels);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    [TestMethod]
    public void TypedLocalFactory_PreservesConfigurationEntryPoint()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"simulacrum-provider-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(
                new LLamaProviderOptions { ModelsDirectoryPath = directory });
            Assert.IsInstanceOfType<LLamaModelProvider>(provider);
            Assert.AreEqual(Provider.LLama, provider.Type);
            Assert.HasCount(0, provider.SupportedModels);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    [TestMethod]
    public void Factory_PreservesInvalidProviderAndMissingAzureEndpointErrors()
    {
        Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider((Provider)int.MaxValue));
        Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider((Provider)int.MaxValue, "test-key"));
        Assert.ThrowsExactly<ArgumentException>(() => ModelProviderFactory.Default.CreateProvider(Provider.Azure, "test-key"));
    }

    [TestMethod]
    public void RenamedApi_PreservesVisibilityFactorySignaturesAndMutableDefaultField()
    {
        Assert.IsTrue(typeof(IModelProvider).IsPublic && typeof(IModelProvider).IsInterface);
        Assert.IsTrue(typeof(IModelProviderFactory).IsPublic && typeof(IModelProviderFactory).IsInterface);
        Assert.IsTrue(typeof(ModelProviderFactory).IsPublic && typeof(ModelProviderFactory).IsSealed);
        Assert.IsTrue(typeof(IModelProviderFactory).IsAssignableFrom(typeof(ModelProviderFactory)));

        foreach (Type factory in new[] { typeof(IModelProviderFactory), typeof(ModelProviderFactory) })
        {
            MethodInfo[] methods = factory.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            Assert.HasCount(3, methods);
            Assert.IsTrue(methods.All(method => method.ReturnType == typeof(IModelProvider)));
            Assert.IsNotNull(factory.GetMethod(nameof(IModelProviderFactory.CreateProvider), [typeof(Provider)]));
            MethodInfo explicitFactory = factory.GetMethod(nameof(IModelProviderFactory.CreateProvider),
                [typeof(Provider), typeof(string), typeof(Uri)])!;
            Assert.IsNotNull(explicitFactory);
            Assert.IsTrue(explicitFactory.GetParameters()[2].IsOptional);
            Assert.IsNull(explicitFactory.GetParameters()[2].DefaultValue);
            Assert.IsNotNull(factory.GetMethod(nameof(IModelProviderFactory.CreateLLamaProvider), [typeof(LLamaProviderOptions)]));
        }

        FieldInfo singleton = typeof(ModelProviderFactory).GetField(nameof(ModelProviderFactory.Default))!;
        Assert.AreEqual(typeof(IModelProviderFactory), singleton.FieldType);
        Assert.IsTrue(singleton.IsPublic && singleton.IsStatic && !singleton.IsInitOnly);
        Assert.IsNotNull(singleton.GetValue(null));

        Type[] internalProviders = [typeof(ModelProvider), typeof(OpenAIModelProvider), typeof(AzureModelProvider), typeof(AnthropicModelProvider),
            typeof(GoogleModelProvider), typeof(DeepSeekModelProvider), typeof(LLamaModelProvider), typeof(OpenRouterModelProvider)];
        Assert.IsTrue(internalProviders.All(type => type.IsNotPublic));
        Type[] renamed = [typeof(IModelProvider), typeof(IModelProviderFactory), typeof(ModelProviderFactory), .. internalProviders];
        foreach (Type type in renamed)
        {
            string formerName = $"{type.Namespace}.{type.Name.Replace("Model", type.IsPublic || type == typeof(ModelProvider)
                ? "AI" : "", StringComparison.Ordinal)}";
            Assert.IsNull(type.Assembly.GetType(formerName), $"Removed type still exists: {formerName}");
        }
    }
}
