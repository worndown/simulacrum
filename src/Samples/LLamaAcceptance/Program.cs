using LLama.Native;
using Simulacrum.Samples.LLamaAcceptance;

if (args.Length != 2)
    throw new ArgumentException("Usage: LLamaAcceptance <Qwen3.5-4B model/projector directory> <image/PDF fixture directory>");

NativeLogConfig.llama_log_set((level, message) =>
{
    if (level is LLamaLogLevel.Warning or LLamaLogLevel.Error) Console.Error.Write(message);
});
foreach (bool streaming in new[] { false, true })
    await AcceptanceScenario.RunAsync(args[0], args[1], streaming);
Console.WriteLine("PACKAGED LLAMA ACCEPTANCE PASSED");
