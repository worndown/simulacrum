using System.Globalization;

namespace Chat;

internal enum ChatAppMode
{
    Config,
    Run
}

internal readonly record struct OptionValue<T>(bool IsSpecified, T? Value)
{
    public static OptionValue<T> Unspecified => default;

    public static OptionValue<T> From(T? value) => new(true, value);
}

internal sealed record ConfigCommandArguments(
    OptionValue<string> Provider,
    OptionValue<string> ModelId,
    OptionValue<string> ApiKey,
    OptionValue<string> Endpoint,
    OptionValue<string> ModelsPath,
    OptionValue<int> ContextSize,
    OptionValue<int> GpuLayers);

internal sealed record RunCommandArguments(
    bool Stream,
    bool Verbose);

internal sealed record ChatCommandLine(
    ChatAppMode Mode,
    ConfigCommandArguments? Config,
    RunCommandArguments? Run);

internal sealed record CommandLineParseResult(
    ChatCommandLine? Command,
    string? Error)
{
    public bool IsSuccess => this.Command is not null && string.IsNullOrEmpty(this.Error);
}

internal static class ChatCommandLineParser
{
    private const string ProviderOption = "--provider";
    private const string ModelOption = "--model";
    private const string ApiKeyOption = "--api-key";
    private const string EndpointOption = "--endpoint";
    private const string ModelsPathOption = "--models-path";
    private const string ContextSizeOption = "--context-size";
    private const string GpuLayersOption = "--gpu-layers";
    private const string StreamOption = "--stream";
    private const string VerboseOption = "--verbose";

    public static CommandLineParseResult Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length == 0)
        {
            return new CommandLineParseResult(null, "Missing mode. Expected 'config' or 'run'.");
        }

        return args[0].ToLowerInvariant() switch
        {
            "config" => ParseConfig(args),
            "run" => ParseRun(args),
            _ => new CommandLineParseResult(null, $"Unknown mode '{args[0]}'. Expected 'config' or 'run'.")
        };
    }

    public static string GetUsage()
    {
        return """
               Usage:
                 Chat config [--provider <openai|azure|anthropic|google|deepseek|llama>] [--model <model-id-or-GGUF-path>] [--api-key <key>] [--endpoint <url>]
                 Local options: --models-path <directory> --context-size <tokens> --gpu-layers <-1|0|positive>
                 Chat run [--stream] [--verbose]

               Chat commands during `run`:
                 /help      Show available commands
                 /new       Start a fresh in-memory conversation
                 /history   Print the current conversation transcript
                 /config    Show the active saved configuration
                 /exit      Exit the application
               """;
    }

    private static CommandLineParseResult ParseConfig(string[] args)
    {
        Dictionary<string, string?> options = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < args.Length; i++)
        {
            string token = args[i];
            if (token is not (ProviderOption or ModelOption or ApiKeyOption or EndpointOption or ModelsPathOption or ContextSizeOption or GpuLayersOption))
            {
                return new CommandLineParseResult(null, $"Unknown option '{token}' for config mode.");
            }

            if (options.ContainsKey(token))
            {
                return new CommandLineParseResult(null, $"Option '{token}' was specified more than once.");
            }

            if (i + 1 >= args.Length)
            {
                return new CommandLineParseResult(null, $"Missing value for option '{token}'.");
            }

            string value = args[++i];
            if (value.StartsWith("--", StringComparison.Ordinal))
            {
                return new CommandLineParseResult(null, $"Missing value for option '{token}'.");
            }

            options[token] = value;
        }

        if (!TryGetInteger(options, ContextSizeOption, out OptionValue<int> context, out string? error) ||
            !TryGetInteger(options, GpuLayersOption, out OptionValue<int> layers, out error))
        {
            return new CommandLineParseResult(null, error);
        }

        if (context.IsSpecified && context.Value <= 0)
        {
            return new CommandLineParseResult(null, "Context size must be positive.");
        }

        if (layers.IsSpecified && layers.Value < -1)
        {
            return new CommandLineParseResult(null, "GPU layers must be -1, 0, or a positive integer.");
        }

        ConfigCommandArguments config = new(
            GetOption(options, ProviderOption),
            GetOption(options, ModelOption),
            GetOption(options, ApiKeyOption),
            GetOption(options, EndpointOption),
            GetOption(options, ModelsPathOption), context, layers);

        return new CommandLineParseResult(new ChatCommandLine(ChatAppMode.Config, config, null), null);
    }

    private static CommandLineParseResult ParseRun(string[] args)
    {
        bool stream = false;
        bool verbose = false;

        for (int i = 1; i < args.Length; i++)
        {
            string token = args[i];
            switch (token)
            {
                case StreamOption:
                    if (stream)
                    {
                        return new CommandLineParseResult(null, $"Option '{StreamOption}' was specified more than once.");
                    }

                    stream = true;
                    break;

                case VerboseOption:
                    if (verbose)
                    {
                        return new CommandLineParseResult(null, $"Option '{VerboseOption}' was specified more than once.");
                    }

                    verbose = true;
                    break;

                default:
                    return new CommandLineParseResult(null, $"Unknown option '{token}' for run mode.");
            }
        }

        return new CommandLineParseResult(new ChatCommandLine(ChatAppMode.Run, null, new RunCommandArguments(stream, verbose)), null);
    }

    private static OptionValue<string> GetOption(Dictionary<string, string?> options, string name)
    {
        return options.TryGetValue(name, out string? value)
            ? OptionValue<string>.From(value)
            : OptionValue<string>.Unspecified;
    }

    private static bool TryGetInteger(Dictionary<string, string?> options, string name, out OptionValue<int> value, out string? error)
    {
        value = default;
        error = null;
        if (!options.TryGetValue(name, out string? text))
        {
            return true;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
        {
            error = $"Option '{name}' must be a 32-bit integer.";
            return false;
        }

        value = OptionValue<int>.From(number);
        return true;
    }
}