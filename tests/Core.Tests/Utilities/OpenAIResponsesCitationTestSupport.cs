using System.Text.Json;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class OpenAIResponsesCitationTestSupport
{
    internal const string OutputIndexKey = "openai.responses.output_index";
    internal const string ContentIndexKey = "openai.responses.content_index";
    internal const string CompletedTextKey = "openai.responses.completed_text";
    internal const string AnnotationIndexKey = "openai.responses.annotation_index";
    internal const string CitationTypeKey = "openai.responses.citation_type";
    internal const string CitedText = "Sources 🧪 — 東京\t\r\n  ";
    internal const string FileText = "File answer.  ";
    internal const string UrlCitation = """{"type":"url_citation","url":"https://example.com/source","title":"Source","start_index":0,"end_index":7}""";
    internal const string FileCitation = """{"type":"file_citation","file_id":"file1","filename":"資料 🧪.pdf","index":4}""";
    internal const string FilePath = """{"type":"file_path","file_id":"file2","index":9}""";

    internal static string TextPart(string text, params string[] annotations)
        => $$"""{"type":"output_text","text":{{JsonSerializer.Serialize(text)}},"annotations":[{{string.Join(",", annotations)}}]}""";

    internal static string[] Items() =>
    [
        MessageItem(string.Join(",", TextPart(CitedText, UrlCitation, FileCitation, FilePath, UrlCitation),
            RefusalPart("refusal between parts"), TextPart(FileText, FileCitation), TextPart(""), TextPart(" \t\r\n "), TextPart("Plain.  "))),
        MessageItem(TextPart("Second source.  ", UrlCitation), "msg2")
    ];

    internal static string CitationEnvelope() => Envelope(output: $"[{string.Join(",", Items())}]");

    internal static string CitationStream(bool deltas = true, bool redundant = true)
    {
        string[] items = Items();
        List<string> events = [ResponseEvent("response.created", Envelope("in_progress", nullUsage: true))];
        if (deltas)
        {
            // Deliberately interleave items and parts. Completion order must govern replay.
            events.Add(TextDelta("Second ", 1, 0, "msg2"));
            events.Add(TextDelta("Sources "));
            events.Add(TextDelta(FileText, contentIndex: 2));
            events.Add(TextDelta(CitedText[8..]));
            events.Add(TextDelta("source.  ", 1, 0, "msg2"));
            events.Add(TextDelta("Plain.  ", contentIndex: 5));
        }

        if (redundant)
        {
            events.Add($$"""{"type":"response.output_text.annotation.added","sequence_number":3,"item_id":"msg1","output_index":0,"content_index":0,"annotation_index":0,"annotation":{{UrlCitation}}}""");
            events.Add($$"""{"type":"response.output_text.done","sequence_number":4,"item_id":"msg1","output_index":0,"content_index":0,"text":{{JsonSerializer.Serialize(CitedText)}}}""");
            events.Add($$"""{"type":"response.content_part.done","sequence_number":5,"item_id":"msg1","output_index":0,"content_index":0,"part":{{TextPart(CitedText, UrlCitation)}}}""");
        }

        events.Add(ItemDone(items[0]));
        if (redundant)
        {
            events.Add(ItemDone(items[0]));
        }

        events.Add(ItemDone(items[1], 1));
        events.Add(ResponseEvent("response.completed", CitationEnvelope()));
        return Sse(events.ToArray());
    }

    internal static void AssertCitationReplay(string body, bool includeEmpty = true)
    {
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement[] actual = request.RootElement.GetProperty("input").EnumerateArray()
            .Where(item => item.TryGetProperty("role", out JsonElement role) && role.GetString() == "assistant")
            .SelectMany(item => item.GetProperty("content").EnumerateArray()).ToArray();
        JsonElement[] expected = Items().SelectMany(item => JsonElement.Parse(item).GetProperty("content").EnumerateArray())
            .Where(part => includeEmpty || part.GetProperty("type").GetString() != "output_text" ||
                           !string.IsNullOrWhiteSpace(part.GetProperty("text").GetString())).ToArray();
        Assert.HasCount(expected.Length, actual);
        for (int i = 0; i < expected.Length; i++)
        {
            JsonElement expectedPart = expected[i];
            if (!includeEmpty && expectedPart.GetProperty("type").GetString() == "output_text" &&
                expectedPart.GetProperty("annotations").GetArrayLength() == 0)
            {
                expectedPart = JsonElement.Parse(TextPart(expectedPart.GetProperty("text").GetString()!.TrimEnd()));
            }

            Assert.IsTrue(JsonElement.DeepEquals(expectedPart, actual[i]), $"Part {i}: expected {expectedPart}, actual {actual[i]}");
        }
    }
}