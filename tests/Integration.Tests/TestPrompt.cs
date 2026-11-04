
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Integration.Tests
{
    public static class TestPrompt
    {
        public static readonly ChatMessage Ping = MessageBuilder.CreateUserMessage("Ping");
        public static readonly ChatMessage Haiku = MessageBuilder.CreateUserMessage("Write haiku about unit testing.");
        public static readonly ChatMessage Archimedes = MessageBuilder.CreateUserMessage("Explain Archimedes’ law to a six years old.");
        public static readonly ChatMessage LocalMcp = MessageBuilder.CreateUserMessage("What the weather will look like at my location tomorrow?");
        public static readonly ChatMessage Biography = MessageBuilder.CreateUserMessage("Write biography of Theodore Roosevelt.");
        public static readonly ChatMessage Riddle = MessageBuilder.CreateUserMessage("There are three sisters in a room. Nobody else is in the room except them. Anna is reading a book. Alice is playing a game of chess. What is the third sister, Amanda, doing?");
        public static readonly ChatMessage WebSearch = MessageBuilder.CreateUserMessage("What are the latest news about North Bend, Washington?");
        public static readonly ChatMessage FileSearch = MessageBuilder.CreateUserMessage("What's the minimal number of directors must be on the board of CopperRidge at Talus?");
    }
}
