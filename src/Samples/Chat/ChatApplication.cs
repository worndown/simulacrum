using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Chat;

namespace Chat;

internal static class ChatApplication
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken = default)
    {
        CommandLineParseResult parseResult = ChatCommandLineParser.Parse(args);
        if (!parseResult.IsSuccess)
        {
            Console.Error.WriteLine(parseResult.Error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(ChatCommandLineParser.GetUsage());
            return 1;
        }

        ChatSettingsStore settingsStore = new();
        ChatCommandLine command = parseResult.Command!;

        try
        {
            return command.Mode switch
            {
                ChatAppMode.Config => await RunConfigAsync(settingsStore, command.Config!, cancellationToken).ConfigureAwait(false),
                ChatAppMode.Run => await RunChatAsync(settingsStore, command.Run!, cancellationToken).ConfigureAwait(false),
                _ => 1
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"Configuration error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunConfigAsync(
        ChatSettingsStore settingsStore,
        ConfigCommandArguments command,
        CancellationToken cancellationToken)
    {
        ChatSettings? existing = await TryLoadSettingsAsync(settingsStore, required: false, cancellationToken).ConfigureAwait(false);
        ChatSettings settings = await ResolveSettingsAsync(existing, command, cancellationToken).ConfigureAwait(false);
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

    private static async Task<int> RunChatAsync(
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

        if (!ChatModelCatalog.TryGetModel(settings.Provider, settings.ModelId, out IModelInfo? model))
        {
            Console.Error.WriteLine($"Saved model '{settings.ModelId}' is not valid for provider '{settings.Provider}'. Run `Chat config` again.");
            return 1;
        }

        using IAIProvider provider = CreateProvider(settings);
        using IChatClient client = provider.GetChatClient(model!);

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

            string? input = ReadChatInput();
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
                    await ExecuteStreamingTurnAsync(conversation, userMessage, command.Verbose, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ExecuteSyncTurnAsync(conversation, userMessage, command.Verbose, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WriteTurnError(ex, command.Verbose);
            }
        }
    }

    private static async Task<ChatSettings> ResolveSettingsAsync(
        ChatSettings? existing,
        ConfigCommandArguments command,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Provider provider = await ResolveProviderAsync(existing, command.Provider).ConfigureAwait(false);
        string modelId = await ResolveModelIdAsync(provider, existing, command.ModelId).ConfigureAwait(false);
        string apiKey = await ResolveApiKeyAsync(provider, existing, command.ApiKey).ConfigureAwait(false);
        string? endpoint = await ResolveEndpointAsync(provider, existing, command.Endpoint).ConfigureAwait(false);

        return new ChatSettings
        {
            Provider = provider,
            ModelId = modelId,
            ApiKey = apiKey,
            Endpoint = endpoint
        };
    }

    private static async Task<Provider> ResolveProviderAsync(ChatSettings? existing, OptionValue<string> providerOption)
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
            string value = Prompt($"Provider [{defaultValue}] ({ChatModelCatalog.GetProviderList()}): ");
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

    private static async Task<string> ResolveModelIdAsync(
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

            string value = Prompt($"Model [{suggestedModel}]: ");
            string modelId = string.IsNullOrWhiteSpace(value) ? suggestedModel : value.Trim();
            if (ChatModelCatalog.TryGetModel(provider, modelId, out _))
            {
                return modelId;
            }

            Console.Error.WriteLine($"Model '{modelId}' is not valid for provider '{provider}'.");
            await Task.Yield();
        }
    }

    private static async Task<string> ResolveApiKeyAsync(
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

            string value = ReadSecret(prompt);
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

    private static async Task<string?> ResolveEndpointAsync(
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

            string value = Prompt(prompt);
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
        bool verbose,
        CancellationToken cancellationToken)
    {
        int messageCountBefore = conversation.Messages.Count;
        IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(userMessage, cancellationToken: cancellationToken).ConfigureAwait(false);
        WriteTurnMessages(conversation.Messages.Skip(messageCountBefore + 1), verbose);

        if (verbose)
        {
            WriteSyncDiagnostics(responses);
        }
    }

    private static async Task ExecuteStreamingTurnAsync(
        Conversation conversation,
        ChatMessage userMessage,
        bool verbose,
        CancellationToken cancellationToken)
    {
        int messageCountBefore = conversation.Messages.Count;
        StreamingTurnDiagnostics diagnostics = new();
        bool assistantHeaderWritten = false;
        bool assistantTextStreamed = false;
        bool reasoningStreamed = false;
        StreamedOutputSection activeSection = StreamedOutputSection.None;

        ChatOptions options = new ChatOptions
        {
            Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High, Output = ReasoningOutput.Full },
            ResponseFormat = ChatResponseFormat.Text
        };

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

    private enum StreamedOutputSection
    {
        None,
        Reasoning,
        AssistantText
    }

    private static void WriteSettingsSummary(string settingsPath, ChatSettings settings)
    {
        Console.WriteLine($"Config file: {settingsPath}");
        Console.WriteLine($"Provider: {settings.Provider}");
        Console.WriteLine($"Model: {settings.ModelId}");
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

    private static IAIProvider CreateProvider(ChatSettings settings)
    {
        Uri? endpoint = settings.Endpoint is null ? null : new Uri(settings.Endpoint);
        return AIProviderFactory.Default.CreateProvider(settings.Provider, settings.ApiKey, endpoint);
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

    private static string Prompt(string prompt)
    {
        Console.Write(prompt);
        return Console.ReadLine() ?? string.Empty;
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

    private static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? string.Empty;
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
}
