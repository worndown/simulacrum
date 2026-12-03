using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationPathTests
    {
        internal static readonly string?[] InvalidPaths =
        [
            null, "", "relative", "relative/path", " /folder", "//", "//folder", "/folder//child",
            "/folder/", "/.", "/..", "/folder/./child", "/folder/../child", "\\folder", "/folder\\child",
            "/folder\0child", "/folder\tchild", "/folder\nchild", "/folder\rchild", "/folder\u007fchild",
            "/folder\u0085child", "/folder\u009fchild",
        ];

        [TestMethod]
        public void NewConversation_DefaultsToRoot()
        {
            IConversation conversation = new Conversation(new FakeChatClient());

            Assert.AreEqual("/", conversation.Path);
            Assert.IsNull(conversation.Name);
        }

        [TestMethod]
        [DataRow("/")]
        [DataRow("/a/A")]
        [DataRow("/ Space / trailing ")]
        [DataRow("/Café/e\u0301/東京/😀")]
        [DataRow("/percent%/under_score/star*/[brackets]")]
        [DataRow("/.../.hidden/file.name")]
        [DataRow("/ ")]
        public void Constructors_PreserveCanonicalPathsExactly(string path)
        {
            ConversationPath.Validate(path);
            IConversation conversation = new Conversation(new FakeChatClient(), path: path);
            IConversation restored = new Conversation(
                conversation.Id, "Independent title", path, conversation.CreatedAt, conversation.UpdatedAt,
                false, false, [], new FakeChatClient());

            Assert.IsTrue(string.Equals(path, conversation.Path, StringComparison.Ordinal));
            Assert.IsTrue(string.Equals(path, restored.Path, StringComparison.Ordinal));
            Assert.AreEqual("Independent title", restored.Name);
        }

        [TestMethod]
        public void ValidationAndConstructors_RejectNoncanonicalPaths()
        {
            foreach (string? path in InvalidPaths)
            {
                Assert.Throws<ArgumentException>(() => ConversationPath.Validate(path!));
                Assert.Throws<ArgumentException>(() => new Conversation(new FakeChatClient(), path: path!));
                Assert.Throws<ArgumentException>(() => new Conversation(
                    Guid.NewGuid(), null, path!, default, default, false, false, [], new FakeChatClient()));
            }
        }

        [TestMethod]
        public void Validation_RejectsEveryControlCharacter()
        {
            foreach (int code in Enumerable.Range(0, 32).Concat(Enumerable.Range(127, 33)))
            {
                string path = $"/folder{(char)code}child";
                ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(() => ConversationPath.Validate(path));
                Assert.AreEqual("path", exception.ParamName);
            }
        }

        [TestMethod]
        public void Query_DefaultsToAllFoldersWithoutDescendants()
        {
            ConversationQuery query = new();
            Assert.IsNull(query.Path);
            Assert.IsFalse(query.IncludeDescendants);
        }
    }
}
