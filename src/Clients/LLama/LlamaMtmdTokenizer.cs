using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using LLama;
using LLama.Native;

namespace Simulacrum.AI.Clients.LLama;

/// <summary>
/// Corrects LLamaSharp 0.30.0's MTMD text length, which includes the terminating NUL byte.
/// Its packaged native backend consumes text_len bytes, turning that terminator into a prompt token.
/// Remove this shim when the upstream binding excludes the terminator.
/// </summary>
internal static class LlamaMtmdTokenizer
{
    private static readonly Lazy<Binding> Native = new(CreateBinding);

    /// <summary>
    /// Tokenizes text and explicit embeddings using the exact UTF-8 length, returning caller-owned native chunks.
    /// </summary>
    internal static SafeMtmdInputChunks Tokenize(MtmdWeights projector, string prompt, SafeMtmdEmbed[] embeddings)
    {
        if (prompt.Contains('\0'))
        {
            throw new InvalidDataException("MTMD chat prompts cannot contain embedded NUL characters.");
        }

        Binding binding = Native.Value;
        IntPtr pointer = binding.Init();
        if (pointer == IntPtr.Zero)
        {
            throw new InvalidOperationException("MTMD failed to allocate input chunks.");
        }

        SafeMtmdInputChunks chunks;
        try
        {
            chunks = (SafeMtmdInputChunks)binding.Constructor.Invoke([pointer]);
        }
        catch
        {
            binding.Free(pointer);
            throw;
        }

        IntPtr text = IntPtr.Zero;
        bool[] references = new bool[embeddings.Length];
        try
        {
            text = Marshal.StringToCoTaskMemUTF8(prompt);
            InputText input = new() { Text = text, TextLength = checked((nuint)Encoding.UTF8.GetByteCount(prompt)), AddSpecial = 0, ParseSpecial = 1 };
            IntPtr[] pointers = new IntPtr[embeddings.Length];
            for (int index = 0; index < embeddings.Length; index++)
            {
                embeddings[index].DangerousAddRef(ref references[index]);
                pointers[index] = embeddings[index].DangerousGetHandle();
            }

            // Explicit embeddings and exact UTF-8 length: recognize template tokens without implicit BOS/EOS/NUL.
            int result = binding.Tokenize(projector.NativeHandle, chunks, in input, pointers, (nuint)pointers.Length);
            if (result != 0)
            {
                throw new InvalidOperationException($"MTMD tokenization failed (error {result}).");
            }

            return chunks;
        }
        catch
        {
            chunks.Dispose();
            throw;
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
            for (int index = embeddings.Length - 1; index >= 0; index--)
            {
                if (references[index])
                {
                    embeddings[index].DangerousRelease();
                }
            }
        }
    }

    /// <summary>
    /// Binds the tokenizer shim to LLamaSharp's loaded MTMD library after checking the expected binding layout.
    /// </summary>
    private static Binding CreateBinding()
    {
        // This package's assembly version is 0.0.0.0; check the affected binding shape instead.
        Type? input = typeof(NativeApi).GetNestedType("mtmd_input_text_native", BindingFlags.NonPublic);
        if (input?.GetField("text_len")?.FieldType != typeof(nuint))
        {
            throw new NotSupportedException("The LLamaSharp MTMD binding shape has changed. Recheck or remove the 0.30.0 tokenizer correction before upgrading.");
        }

        _ = NativeApi.MtmdDefaultMarker(); // Use LLamaSharp's configured CPU/GPU library selection.

        // Reuse the exact loaded library, including custom WithLibrary paths. Never select a second backend.
        IntPtr library = (IntPtr)(typeof(NativeApi).GetField("_loadedMtmdHandle", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null)
                                  ?? throw new NotSupportedException("Cannot access LLamaSharp 0.30.0's loaded MTMD library handle."));
        if (library == IntPtr.Zero)
        {
            throw new NotSupportedException("The configured MTMD library handle is unavailable.");
        }

        T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
        ConstructorInfo constructor = typeof(SafeMtmdInputChunks).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, [typeof(IntPtr)], modifiers: null) ?? throw new NotSupportedException("MTMD chunk ownership constructor is unavailable.");
        return new Binding(Export<InitChunks>("mtmd_input_chunks_init"), Export<FreeChunks>("mtmd_input_chunks_free"),
            Export<TokenizeNative>("mtmd_tokenize"), constructor);
    }

    /// <summary>
    /// Represents the native MTMD text input layout, including its explicit UTF-8 byte length.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct InputText
    {
        public IntPtr Text;
        public nuint TextLength;
        public byte AddSpecial;
        public byte ParseSpecial;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr InitChunks();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeChunks(IntPtr chunks);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int TokenizeNative(SafeMtmdModelHandle model, SafeMtmdInputChunks chunks, in InputText text,
        [In] IntPtr[] embeddings, nuint count);

    /// <summary>
    /// Holds native chunk allocation, release, and tokenization delegates and the safe-handle constructor.
    /// </summary>
    /// <param name="Init">The native chunk allocation delegate.</param>
    /// <param name="Free">The native chunk release delegate.</param>
    /// <param name="Tokenize">The native text and embedding tokenization delegate.</param>
    /// <param name="Constructor">The constructor that transfers native chunk ownership to a safe handle.</param>
    private sealed record Binding(InitChunks Init, FreeChunks Free, TokenizeNative Tokenize, ConstructorInfo Constructor);
}