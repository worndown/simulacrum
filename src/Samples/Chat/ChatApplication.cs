using System.Globalization;
using LLama.Native;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Chat;

internal sealed class ChatApplication
{
    private readonly Action<int> initializeLocalBackend;
    private readonly Func<string?>? inputReader;
    private readonly IAIProviderFactory providerFactory;
    private readonly ChatSettingsStore settingsStore;
    private bool localStartup;

    private ChatApplication(ChatSettingsStore settingsStore, IAIProviderFactory providerFactory,
        Func<string?>? inputReader, Action<int> initializeLocalBackend)
    {
        this.settingsStore = settingsStore;
        this.providerFactory = providerFactory;
        this.inputReader = inputReader;
        this.initializeLocalBackend = initializeLocalBackend;
    }

    public static Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default) =>
        new ChatApplication(new ChatSettingsStore(), AIProviderFactory.Default, null, InitializeLocalBackend).ExecuteAsync(args, cancellationToken);

    internal static Task<int> RunAsync(string[] args, ChatSettingsStore settingsStore, IAIProviderFactory providerFactory,
        Func<string?> inputReader, CancellationToken cancellationToken = default, Action<int>? initializeLocalBackend = null)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(providerFactory);
        ArgumentNullException.ThrowIfNull(inputReader);
        return new ChatApplication(settingsStore, providerFactory, inputReader, initializeLocalBackend ?? InitializeLocalBackend)
            .ExecuteAsync(args, cancellationToken);
    }

    internal static ChatOptions? CreateTurnOptions(Provider provider, bool streaming)
    {
        if (provider == Provider.LLama)
        {
            return new ChatOptions { ResponseFormat = ChatResponseFormat.Text };
        }

        return streaming
            ? new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High, Output = ReasoningOutput.Full },
                ResponseFormat = ChatResponseFormat.Text
            }
            : null;
    }

    internal static void WriteStreamingCompletionMessages(
        IEnumerable<ChatMessage> messages,
        bool verbose,
        bool suppressFirstAssistantHeader,
        bool suppressFirstAssistantText,
        bool suppressFirstAssistantReasoning)
    {
        bool firstAssistantHandled = false;

        foreach (ChatMessage message in messages)
        {
            bool isFirstStreamedAssistant = suppressFirstAssistantHeader &&
                                            !firstAssistantHandled &&
                                            message.Role == ChatRole.Assistant;

            List<string> lines = DescribeMessage(
                message,
                verbose,
                includeText: !(isFirstStreamedAssistant && suppressFirstAssistantText),
                includeReasoning: !(isFirstStreamedAssistant && suppressFirstAssistantReasoning));
            WriteMessageLines(message.Role, lines, includeRoleHeader: !isFirstStreamedAssistant);

            if (isFirstStreamedAssistant)
            {
                firstAssistantHandled = true;
            }
        }
    }

    internal static List<string> DescribeMessage(
        ChatMessage message,
        bool verbose,
        bool includeText = true,
        bool includeReasoning = true)
    {
        List<string> lines = new();

        if (includeText && !string.IsNullOrWhiteSpace(message.Text))
        {
            lines.Add(message.Text);
        }

        if (includeReasoning && verbose && !string.IsNullOrWhiteSpace(message.ReasoningText))
        {
            lines.Add($"[reasoning] {message.ReasoningText}");
        }

        foreach (FunctionCallContent functionCall in message.Contents.OfType<FunctionCallContent>())
        {
            string arguments = functionCall.Arguments?.Count > 0
                ? string.Join(", ", functionCall.Arguments.Select(kvp => $"{kvp.Key}={kvp.Value}"))
                : string.Empty;
            lines.Add(string.IsNullOrEmpty(arguments)
                ? $"[tool call] {functionCall.Name}"
                : $"[tool call] {functionCall.Name}({arguments})");
        }

        foreach (FunctionResultContent functionResult in message.Contents.OfType<FunctionResultContent>())
        {
            lines.Add($"[tool result] {functionResult.Result}");
        }

        foreach (DataContent data in message.Contents.OfType<DataContent>())
        {
            lines.Add($"[data] {data.Name ?? "<unnamed>"} ({data.MediaType})");
        }

        foreach (UriContent uri in message.Contents.OfType<UriContent>())
        {
            lines.Add($"[uri] {uri.Uri}");
        }

        return lines;
    }

    internal static bool TryGetRoleColor(ChatRole role, out ConsoleColor color)
    {
        if (string.Equals(role.Value, "user", StringComparison.Ordinal))
        {
            color = ConsoleColor.Cyan;
            return true;
        }

        color = default;
        return false;
    }

    private static void InitializeLocalBackend(int layers)
    {
        // Backend selection is process-wide and must precede the first model load.
        if (layers == 0)
        {
            NativeLibraryConfig.All.WithCuda(false).WithVulkan(false);
        }

        NativeLogConfig.llama_log_set((level, message) =>
        {
            if (level is LLamaLogLevel.Warning or LLamaLogLevel.Error)
            {
                Console.Error.Write(message);
            }
        });
    }

    private static string? NormalizeEndpoint(Provider provider, string? value, string? currentEndpoint)
    {
        if (provider == Provider.Google)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            return currentEndpoint;
        }

        string trimmed = value.Trim();
        if (trimmed == "-")
        {
            return null;
        }

        return trimmed;
    }

    private static void ValidateEndpoint(Provider provider, string? endpoint)
    {
        if (provider == Provider.Azure && string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException("Endpoint is required for Azure.");
        }

        if (!string.IsNullOrWhiteSpace(endpoint) &&
            (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) ||
             (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            throw new InvalidOperationException("Endpoint must be an absolute http or https URI.");
        }
    }

    private static async Task ExecuteSyncTurnAsync(
        Conversation conversation,
        ChatMessage userMessage,
        Provider provider,
        bool verbose,
        CancellationToken cancellationToken)
    {
        int messageCountBefore = conversation.Messages.Count;
        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(userMessage, CreateTurnOptions(provider, streaming: false), cancellationToken).ConfigureAwait(false);
        WriteTurnMessages(conversation.Messages.Skip(messageCountBefore + 1), verbose);

        if (verbose)
        {
            WriteSyncDiagnostics(responses);
        }
    }

    private static async Task ExecuteStreamingTurnAsync(
        Conversation conversation,
        ChatMessage userMessage,
        Provider provider,
        bool verbose,
        CancellationToken cancellationToken)
    {
        int messageCountBefore = conversation.Messages.Count;
        StreamingTurnDiagnostics diagnostics = new();
        bool assistantHeaderWritten = false;
        bool assistantTextStreamed = false;
        bool reasoningStreamed = false;
        StreamedOutputSection activeSection = StreamedOutputSection.None;

        ChatOptions? options = CreateTurnOptions(provider, streaming: true);

        await foreach (ChatResponseUpdate update in conversation
                           .CompleteStreamingAsync(userMessage, options, cancellationToken)
                           .ConfigureAwait(false))
        {
            diagnostics.Add(update);
            foreach (AIContent content in update.Contents)
            {
                if (content is TextReasoningContent reasoning &&
                    !string.IsNullOrEmpty(reasoning.Text))
                {
                    if (activeSection == StreamedOutputSection.AssistantText)
                    {
                        ResetConsoleColor();
                        Console.WriteLine();
                    }

                    if (activeSection != StreamedOutputSection.Reasoning)
                    {
                        Console.WriteLine("[reasoning]");
                        activeSection = StreamedOutputSection.Reasoning;
                    }

                    Console.Write(reasoning.Text);
                    reasoningStreamed = true;
                    continue;
                }

                if (content is TextContent text && !string.IsNullOrEmpty(text.Text))
                {
                    if (activeSection == StreamedOutputSection.Reasoning)
                    {
                        ResetConsoleColor();
                        Console.WriteLine();
                    }

                    if (!assistantHeaderWritten)
                    {
                        WriteMessageHeader(ChatRole.Assistant);
                        assistantHeaderWritten = true;
                    }

                    activeSection = StreamedOutputSection.AssistantText;
                    WriteAssistantStream(text.Text);
                    assistantTextStreamed = true;
                }
            }
        }

        IReadOnlyList<ChatMessage> newMessages = conversation.Messages.Skip(messageCountBefore + 1).ToList();
        foreach (ChatMessage message in newMessages)
        {
            diagnostics.Add(message);
        }

        if (assistantTextStreamed || reasoningStreamed)
        {
            ResetConsoleColor();
            Console.WriteLine();
            WriteStreamingCompletionMessages(
                newMessages,
                verbose,
                suppressFirstAssistantHeader: assistantHeaderWritten || reasoningStreamed,
                suppressFirstAssistantText: assistantTextStreamed,
                suppressFirstAssistantReasoning: reasoningStreamed);
        }
        else
        {
            WriteTurnMessages(newMessages, verbose);
        }

        if (verbose)
        {
            WriteStreamingDiagnostics(diagnostics);
        }
    }

    private static void WriteTurnMessages(IEnumerable<ChatMessage> messages, bool verbose)
    {
        foreach (ChatMessage message in messages)
        {
            WriteMessage(message, verbose, includeRoleHeader: true);
        }
    }

    private static void WriteConversationHistory(Conversation conversation, bool verbose)
    {
        if (conversation.Messages.Count == 0)
        {
            Console.WriteLine("Conversation is empty.");
            return;
        }

        foreach (ChatMessage message in conversation.Messages)
        {
            WriteMessage(message, verbose, includeRoleHeader: true);
        }
    }

    private static void WriteMessage(ChatMessage message, bool verbose, bool includeRoleHeader)
    {
        List<string> lines = DescribeMessage(message, verbose);
        WriteMessageLines(message.Role, lines, includeRoleHeader);
    }

    private static void WriteMessageLines(ChatRole role, List<string> lines, bool includeRoleHeader)
    {
        if (lines.Count == 0)
        {
            return;
        }

        WriteWithRoleColor(role, () =>
        {
            if (includeRoleHeader)
            {
                WriteMessageHeader(role);
            }

            foreach (string line in lines)
            {
                Console.WriteLine(line);
            }
        });
    }

    private static void WriteSyncDiagnostics(IReadOnlyList<ChatResponse> responses)
    {
        for (int i = 0; i < responses.Count; i++)
        {
            ChatResponse response = responses[i];
            Console.WriteLine($"[debug] call {i + 1}: model={response.ModelId ?? "<unknown>"}, finish={response.FinishReason?.Value ?? "<unknown>"}, usage={FormatUsage(response.Usage)}");

            string reasoning = string.Concat(response.Messages.Select(m => m.ReasoningText));
            if (!string.IsNullOrWhiteSpace(reasoning))
            {
                Console.WriteLine($"[debug] call {i + 1} reasoning: {reasoning}");
            }
        }
    }

    private static void WriteStreamingDiagnostics(StreamingTurnDiagnostics diagnostics)
    {
        Console.WriteLine($"[debug] model={diagnostics.ModelId ?? "<unknown>"}, finish={diagnostics.FinishReason?.Value ?? "<unknown>"}, usage={FormatUsage(diagnostics.Usage)}");
        if (!string.IsNullOrWhiteSpace(diagnostics.Reasoning))
        {
            Console.WriteLine($"[debug] reasoning: {diagnostics.Reasoning}");
        }
    }

    private static string FormatUsage(UsageDetails? usage)
    {
        return usage is null
            ? "<none>"
            : $"input={usage.InputTokenCount}, output={usage.OutputTokenCount}";
    }

    private static void WriteSettingsSummary(string settingsPath, ChatSettings settings)
    {
        Console.WriteLine($"Config file: {settingsPath}");
        Console.WriteLine($"Provider: {settings.Provider}");
        Console.WriteLine($"Model: {settings.ModelId}");
        if (settings.Provider == Provider.LLama)
        {
            Console.WriteLine($"Models directory: {settings.ModelsDirectoryPath}");
            Console.WriteLine($"GGUF file: {settings.ModelPath}");
            Console.WriteLine($"Context size: {settings.ContextSize}");
            Console.WriteLine($"GPU layers: {settings.GpuLayerCount} (-1 = all, 0 = CPU)");
            return;
        }

        Console.WriteLine($"API key: {MaskSecret(settings.ApiKey)}");
        Console.WriteLine($"Endpoint: {settings.Endpoint ?? "<default>"}");
    }

    private static string MaskSecret(string secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return "<empty>";
        }

        if (secret.Length <= 4)
        {
            return new string('*', secret.Length);
        }

        return $"{new string('*', secret.Length - 4)}{secret[^4..]}";
    }

    private static void WriteTurnError(Exception ex, bool verbose)
    {
        Console.Error.WriteLine(verbose
            ? ex.ToString()
            : $"{ex.GetType().Name}: {ex.Message}");
    }

    private static void WritePrompt()
    {
        WriteWithColor(ConsoleColor.Cyan, () => Console.Write("> "));
    }

    private static void WriteAssistantStream(string text)
    {
        Console.Write(text);
    }

    private static void WriteMessageHeader(ChatRole role)
    {
        WriteWithRoleColor(role, () => Console.WriteLine($"[{role}]"));
    }

    private static void WriteWithRoleColor(ChatRole role, Action action)
    {
        if (TryGetRoleColor(role, out ConsoleColor color))
        {
            WriteWithColor(color, action);
            return;
        }

        action();
    }

    private static void WriteWithColor(ConsoleColor color, Action action)
    {
        ConsoleColor originalColor = Console.ForegroundColor;
        Console.ForegroundColor = color;

        try
        {
            action();
        }
        finally
        {
            Console.ForegroundColor = originalColor;
        }
    }

    private static void ResetConsoleColor()
    {
        Console.ResetColor();
    }

    private static async Task<ChatSettings> LoadRequiredSettingsAsync(ChatSettingsStore settingsStore, CancellationToken cancellationToken)
    {
        ChatSettings? settings = await TryLoadSettingsAsync(settingsStore, required: true, cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            throw new InvalidOperationException("No saved configuration was found. Run `Chat config` first.");
        }

        settings = ChatSettingsValidator.Normalize(settings);
        IReadOnlyList<string> errors = ChatSettingsValidator.Validate(settings);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"{string.Join(" ", errors)} Run `Chat config` again.");
        }

        return settings;
    }

    private static async Task<ChatSettings?> TryLoadSettingsAsync(
        ChatSettingsStore settingsStore,
        bool required,
        CancellationToken cancellationToken)
    {
        ChatSettings? settings = await settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (required && settings is null)
        {
            throw new InvalidOperationException("No saved configuration was found. Run `Chat config` first.");
        }

        return settings;
    }

    private static string? ReadChatInput()
    {
        WritePrompt();
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine();
        }

        List<char> chars = new();
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return new string(chars.ToArray());
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (chars.Count > 0)
                {
                    chars.RemoveAt(chars.Count - 1);
                    WriteWithColor(ConsoleColor.Cyan, static () => Console.Write("\b \b"));
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                chars.Add(key.KeyChar);
                char keyChar = key.KeyChar;
                WriteWithColor(ConsoleColor.Cyan, () => Console.Write(keyChar));
            }
        }
    }

    private async Task<int> ExecuteAsync(string[] args, CancellationToken cancellationToken)
    {
        CommandLineParseResult parseResult = ChatCommandLineParser.Parse(args);
        if (!parseResult.IsSuccess)
        {
            Console.Error.WriteLine(parseResult.Error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(ChatCommandLineParser.GetUsage());
            return 1;
        }

        ChatCommandLine command = parseResult.Command!;

        try
        {
            return command.Mode switch
            {
                ChatAppMode.Config => await this.RunConfigAsync(this.settingsStore, command.Config!, cancellationToken).ConfigureAwait(false),
                ChatAppMode.Run => await this.RunChatAsync(this.settingsStore, command.Run!, cancellationToken).ConfigureAwait(false),
                _ => 1
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine(command.Run?.Verbose == true ? ex.ToString() : $"{(command.Mode == ChatAppMode.Config ? "Configuration" : "Startup")} error: {ex.Message}");
            Console.Error.WriteLine("Run `Chat config` to check the saved configuration.");
            if (this.localStartup)
            {
                Console.Error.WriteLine("Check backend availability and model memory requirements; reduce context size or GPU layers if needed.");
            }

            return 1;
        }
    }

    private async Task<int> RunConfigAsync(
        ChatSettingsStore settingsStore,
        ConfigCommandArguments command,
        CancellationToken cancellationToken)
    {
        ChatSettings? existing = await TryLoadSettingsAsync(settingsStore, required: false, cancellationToken).ConfigureAwait(false);
        ChatSettings settings = await this.ResolveSettingsAsync(existing, command, cancellationToken).ConfigureAwait(false);
        settings = ChatSettingsValidator.Normalize(settings);

        IReadOnlyList<string> validationErrors = ChatSettingsValidator.Validate(settings);
        if (validationErrors.Count > 0)
        {
            foreach (string error in validationErrors)
            {
                Console.Error.WriteLine(error);
            }

            return 1;
        }

        await settingsStore.SaveAsync(settings, cancellationToken).ConfigureAwait(false);

        Console.WriteLine($"Saved settings to {settingsStore.SettingsPath}");
        WriteSettingsSummary(settingsStore.SettingsPath, settings);
        return 0;
    }

    private async Task<int> RunChatAsync(
        ChatSettingsStore settingsStore,
        RunCommandArguments command,
        CancellationToken cancellationToken)
    {
        ChatSettings settings;
        try
        {
            settings = await LoadRequiredSettingsAsync(settingsStore, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        cancellationToken.ThrowIfCancellationRequested();
        this.localStartup = settings.Provider == Provider.LLama;
        using IAIProvider provider = this.CreateProvider(settings);
        IModelInfo? model;
        if (settings.Provider == Provider.LLama)
        {
            model = ChatLocalModels.FindByPath(provider.SupportedModels, settings.ModelPath)
                    ?? throw new InvalidOperationException($"Saved GGUF '{settings.ModelPath}' is not a discoverable chat model. Run `Chat config` again.");
            ChatLocalModels.ValidateContext(model, settings.ContextSize!.Value);
            settings = settings with { ModelId = model.Id };
            Console.WriteLine($"Loading local model: {settings.ModelPath}");
            this.initializeLocalBackend(settings.GpuLayerCount!.Value);
        }
        else if (!ChatModelCatalog.TryGetModel(settings.Provider, settings.ModelId, out model))
        {
            Console.Error.WriteLine($"Saved model '{settings.ModelId}' is not valid for provider '{settings.Provider}'. Run `Chat config` again.");
            return 1;
        }

        using IChatClient client = settings.Provider == Provider.LLama
            ? provider.GetChatClient(model!, settings.ContextSize!.Value, settings.GpuLayerCount!.Value)
            : provider.GetChatClient(model!);

        Console.WriteLine("Interactive chat session started.");
        Console.WriteLine("Type /help for commands.");
        if (command.Verbose)
        {
            WriteSettingsSummary(settingsStore.SettingsPath, settings);
        }

        Conversation conversation = new(client);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? input = this.inputReader is null ? ReadChatInput() : this.inputReader();
            if (input is null)
            {
                Console.WriteLine();
                return 0;
            }

            SessionInput sessionInput = SessionCommandParser.Parse(input);
            switch (sessionInput.Kind)
            {
                case SessionCommandKind.Help:
                    Console.WriteLine(ChatCommandLineParser.GetUsage());
                    continue;

                case SessionCommandKind.New:
                    conversation = new Conversation(client);
                    Console.WriteLine("Started a new in-memory conversation.");
                    continue;

                case SessionCommandKind.History:
                    WriteConversationHistory(conversation, command.Verbose);
                    continue;

                case SessionCommandKind.Config:
                    WriteSettingsSummary(settingsStore.SettingsPath, settings);
                    continue;

                case SessionCommandKind.Exit:
                    return 0;

                case SessionCommandKind.Unknown:
                    Console.Error.WriteLine($"Unknown command '{sessionInput.Value}'. Type /help for the list of commands.");
                    continue;

                case SessionCommandKind.UserMessage:
                    if (string.IsNullOrWhiteSpace(sessionInput.Value))
                    {
                        continue;
                    }

                    break;
            }

            try
            {
                ChatMessage userMessage = await MessageBuilder
                    .CreateUserMessageAsync(sessionInput.Value!, cancellation: cancellationToken)
                    .ConfigureAwait(false);

                if (command.Stream)
                {
                    await ExecuteStreamingTurnAsync(conversation, userMessage, settings.Provider, command.Verbose, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ExecuteSyncTurnAsync(conversation, userMessage, settings.Provider, command.Verbose, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WriteTurnError(ex, command.Verbose);
            }
        }
    }

    private async Task<ChatSettings> ResolveSettingsAsync(
        ChatSettings? existing,
        ConfigCommandArguments command,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Provider provider = await this.ResolveProviderAsync(existing, command.Provider).ConfigureAwait(false);
        if (provider == Provider.LLama)
        {
            if (command.ApiKey.IsSpecified || command.Endpoint.IsSpecified)
            {
                throw new InvalidOperationException("LLama uses local models; --api-key and --endpoint are cloud-only options.");
            }

            return await this.ResolveLocalSettingsAsync(existing, command, cancellationToken).ConfigureAwait(false);
        }

        if (command.ModelsPath.IsSpecified || command.ContextSize.IsSpecified || command.GpuLayers.IsSpecified)
        {
            throw new InvalidOperationException("--models-path, --context-size, and --gpu-layers require --provider llama.");
        }

        string modelId = await this.ResolveModelIdAsync(provider, existing, command.ModelId).ConfigureAwait(false);
        string apiKey = await this.ResolveApiKeyAsync(provider, existing, command.ApiKey).ConfigureAwait(false);
        string? endpoint = await this.ResolveEndpointAsync(provider, existing, command.Endpoint).ConfigureAwait(false);

        return new ChatSettings
        {
            Provider = provider,
            ModelId = modelId,
            ApiKey = apiKey,
            Endpoint = endpoint
        };
    }

    private async Task<Provider> ResolveProviderAsync(ChatSettings? existing, OptionValue<string> providerOption)
    {
        if (providerOption.IsSpecified)
        {
            if (!ChatModelCatalog.TryParseProvider(providerOption.Value, out Provider provider))
            {
                throw new InvalidOperationException($"Unknown provider '{providerOption.Value}'. Expected one of: {ChatModelCatalog.GetProviderList()}.");
            }

            return provider;
        }

        Provider? current = existing?.Provider;
        while (true)
        {
            string defaultValue = current?.ToString() ?? Provider.OpenAI.ToString();
            string value = this.Prompt($"Provider [{defaultValue}] ({ChatModelCatalog.GetProviderList()}): ");
            if (string.IsNullOrWhiteSpace(value))
            {
                return current ?? Provider.OpenAI;
            }

            if (ChatModelCatalog.TryParseProvider(value, out Provider provider))
            {
                return provider;
            }

            Console.Error.WriteLine($"Unknown provider '{value}'. Expected one of: {ChatModelCatalog.GetProviderList()}.");
            await Task.Yield();
        }
    }

    private async Task<ChatSettings> ResolveLocalSettingsAsync(ChatSettings? existing,
        ConfigCommandArguments command, CancellationToken cancellationToken)
    {
        ChatSettings? current = existing?.Provider == Provider.LLama ? existing : null;
        string? suggestedDirectory = current?.ModelsDirectoryPath ?? SystemUtil.GetEnvironmentVariableValue("LLAMA_MODELS_PATH");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string directoryText = command.ModelsPath.IsSpecified
                ? command.ModelsPath.Value ?? string.Empty
                : this.Prompt($"Models directory [{suggestedDirectory ?? "required"}]: ");
            if (!command.ModelsPath.IsSpecified && string.IsNullOrWhiteSpace(directoryText))
            {
                directoryText = suggestedDirectory ?? string.Empty;
            }

            IAIProvider discovery;
            string directory;
            try
            {
                if (string.IsNullOrWhiteSpace(directoryText))
                {
                    throw new InvalidOperationException("Models directory is required.");
                }

                directory = Path.GetFullPath(directoryText.Trim());

                // This creates a metadata catalog only. Native weights are loaded exclusively in run mode.
                discovery = this.providerFactory.CreateLLamaProvider(new LLamaProviderOptions { ModelsDirectoryPath = directory });
            }
            catch (Exception ex) when (!command.ModelsPath.IsSpecified &&
                                       (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException))
            {
                Console.Error.WriteLine(ex.Message);
                await Task.Yield();
                continue;
            }

            using (discovery)
            {
                IModelInfo[] models = ChatLocalModels.Catalog(discovery, directory);
                if (models.Length == 0)
                {
                    throw new InvalidOperationException($"No eligible GGUF chat models were found in '{directory}'.");
                }

                IModelInfo suggestedModel = ChatLocalModels.FindByPath(models, current?.ModelPath) ?? models[0];
                IModelInfo selected;
                if (command.ModelId.IsSpecified)
                {
                    selected = ChatLocalModels.Select(models, directory, command.ModelId.Value ?? string.Empty, allowNumber: false);
                }
                else
                {
                    Console.WriteLine("Available local models:");
                    for (int index = 0; index < models.Length; index++)
                    {
                        IModelInfo model = models[index];
                        string marker = ReferenceEquals(model, suggestedModel) ? " (default)" : string.Empty;
                        Console.WriteLine($"  {index + 1}. {model.Id} | {model.Name} | {Path.GetRelativePath(directory, ChatLocalModels.ModelPath(model))}{marker}");
                    }

                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string value = this.Prompt($"Model number, ID, or GGUF path [{Path.GetRelativePath(directory, ChatLocalModels.ModelPath(suggestedModel))}]: ");
                        try
                        {
                            selected = string.IsNullOrWhiteSpace(value) ? suggestedModel : ChatLocalModels.Select(models, directory, value, allowNumber: true);
                            break;
                        }
                        catch (InvalidOperationException ex)
                        {
                            Console.Error.WriteLine(ex.Message);
                            await Task.Yield();
                        }
                    }
                }

                int suggestedContext = current?.ContextSize is { } savedContext && savedContext > 0 && savedContext <= selected.ContextLength
                    ? savedContext
                    : Math.Min(8192, selected.ContextLength);
                int context = await this.ResolveIntegerAsync(command.ContextSize, "Context size", suggestedContext,
                    value => ChatLocalModels.ValidateContext(selected, value), cancellationToken).ConfigureAwait(false);
                int layers = await this.ResolveIntegerAsync(command.GpuLayers, "GPU layers (-1 = all, 0 = CPU, positive = partial)",
                    current?.GpuLayerCount is >= -1 ? current.GpuLayerCount.Value : -1,
                    value =>
                    {
                        if (value < -1)
                        {
                            throw new InvalidOperationException("GPU layers must be -1, 0, or a positive integer.");
                        }
                    }, cancellationToken).ConfigureAwait(false);
                return new ChatSettings
                {
                    Provider = Provider.LLama, ModelId = selected.Id, ModelsDirectoryPath = directory,
                    ModelPath = Path.GetFullPath(ChatLocalModels.ModelPath(selected)), ContextSize = context, GpuLayerCount = layers
                };
            }
        }
    }

    private async Task<int> ResolveIntegerAsync(OptionValue<int> option, string name, int suggested,
        Action<int> validate, CancellationToken cancellationToken)
    {
        if (option.IsSpecified)
        {
            validate(option.Value);
            return option.Value;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text = this.Prompt($"{name} [{suggested}]: ");
            try
            {
                int value = suggested;
                if (!string.IsNullOrWhiteSpace(text) && !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    throw new InvalidOperationException($"{name} must be a 32-bit integer.");
                }

                validate(value);
                return value;
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                await Task.Yield();
            }
        }
    }

    private async Task<string> ResolveModelIdAsync(
        Provider provider,
        ChatSettings? existing,
        OptionValue<string> modelOption)
    {
        string? currentModel = existing?.Provider == provider ? existing.ModelId : null;
        if (modelOption.IsSpecified)
        {
            string modelId = modelOption.Value?.Trim() ?? string.Empty;
            if (ChatModelCatalog.TryGetModel(provider, modelId, out _))
            {
                return modelId;
            }

            throw new InvalidOperationException($"Model '{modelId}' is not valid for provider '{provider}'.");
        }

        while (true)
        {
            string suggestedModel = currentModel ?? ChatModelCatalog.GetSuggestedModelId(provider);
            Console.WriteLine($"Available models for {provider}:");
            foreach (IModelInfo model in ChatModelCatalog.GetModels(provider))
            {
                string marker = string.Equals(model.Id, suggestedModel, StringComparison.OrdinalIgnoreCase) ? " (default)" : string.Empty;
                Console.WriteLine($"  {model.Id}{marker}");
            }

            string value = this.Prompt($"Model [{suggestedModel}]: ");
            string modelId = string.IsNullOrWhiteSpace(value) ? suggestedModel : value.Trim();
            if (ChatModelCatalog.TryGetModel(provider, modelId, out _))
            {
                return modelId;
            }

            Console.Error.WriteLine($"Model '{modelId}' is not valid for provider '{provider}'.");
            await Task.Yield();
        }
    }

    private async Task<string> ResolveApiKeyAsync(
        Provider provider,
        ChatSettings? existing,
        OptionValue<string> apiKeyOption)
    {
        string? currentApiKey = existing?.Provider == provider ? existing.ApiKey : null;
        if (apiKeyOption.IsSpecified)
        {
            if (string.IsNullOrWhiteSpace(apiKeyOption.Value))
            {
                throw new InvalidOperationException("API key is required.");
            }

            return apiKeyOption.Value.Trim();
        }

        while (true)
        {
            string prompt = currentApiKey is null
                ? "API key: "
                : $"API key [press Enter to keep {MaskSecret(currentApiKey)}]: ";

            string value = this.ReadSecret(prompt);
            if (string.IsNullOrWhiteSpace(value))
            {
                if (!string.IsNullOrWhiteSpace(currentApiKey))
                {
                    return currentApiKey;
                }

                Console.Error.WriteLine("API key is required.");
                await Task.Yield();
                continue;
            }

            return value.Trim();
        }
    }

    private async Task<string?> ResolveEndpointAsync(
        Provider provider,
        ChatSettings? existing,
        OptionValue<string> endpointOption)
    {
        if (provider == Provider.Google)
        {
            return null;
        }

        string? currentEndpoint = existing?.Provider == provider ? existing.Endpoint : null;

        if (endpointOption.IsSpecified)
        {
            string? endpoint = NormalizeEndpoint(provider, endpointOption.Value, currentEndpoint);
            ValidateEndpoint(provider, endpoint);
            return endpoint;
        }

        while (true)
        {
            string prompt = provider == Provider.Azure
                ? $"Endpoint [{currentEndpoint ?? "required"}]: "
                : $"Endpoint [{currentEndpoint ?? "optional"}] (Enter to keep, '-' to clear): ";

            string value = this.Prompt(prompt);
            string? endpoint = NormalizeEndpoint(provider, value, currentEndpoint);

            try
            {
                ValidateEndpoint(provider, endpoint);
                return endpoint;
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                await Task.Yield();
            }
        }
    }

    private IAIProvider CreateProvider(ChatSettings settings)
    {
        if (settings.Provider == Provider.LLama)
        {
            return this.providerFactory.CreateLLamaProvider(new LLamaProviderOptions
            {
                ModelsDirectoryPath = settings.ModelsDirectoryPath,
                ModelOverrides = new Dictionary<string, LLamaModelOptions>
                {
                    [settings.ModelPath!] = new() { EnableVision = false }
                }
            });
        }

        Uri? endpoint = settings.Endpoint is null ? null : new Uri(settings.Endpoint);
        return this.providerFactory.CreateProvider(settings.Provider, settings.ApiKey, endpoint);
    }

    private string Prompt(string prompt)
    {
        Console.Write(prompt);
        return (this.inputReader is null ? Console.ReadLine() : this.inputReader())
               ?? throw new InvalidOperationException("Input ended before configuration was completed.");
    }

    private string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        if (this.inputReader is not null || Console.IsInputRedirected)
        {
            return (this.inputReader is null ? Console.ReadLine() : this.inputReader())
                   ?? throw new InvalidOperationException("Input ended before configuration was completed.");
        }

        List<char> chars = new();

        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return new string(chars.ToArray());
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (chars.Count > 0)
                {
                    chars.RemoveAt(chars.Count - 1);
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                chars.Add(key.KeyChar);
            }
        }
    }

    private enum StreamedOutputSection
    {
        None,
        Reasoning,
        AssistantText
    }
}