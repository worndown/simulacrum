using System.Reflection;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Services;
using Moq;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Execution;

namespace AI.Tests.Execution
{
    [TestClass]
    public sealed class ConversationExecutionContractTests
    {
        private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

        [TestMethod]
        public async Task ExternalService_WithOnlyOriginalMembers_StillWorksAndRejectsScopesExplicitly()
        {
            IConversationService service = new LegacyService();
            using var client = new Chat.FakeChatClient();
            var message = new ChatMessage(ChatRole.User, "hello");
            Guid id = await service.CreateConversationAsync(client, message);
            Assert.AreEqual("legacy", (await service.CompleteAsync(id, client, message))[0].Text);
            var updates = new List<ChatResponseUpdate>();
            await foreach (var update in service.CompleteStreamingAsync(id, client, message)) { updates.Add(update); }
            Assert.AreEqual("legacy stream", updates.Single().Text);
            await Assert.ThrowsAsync<NotSupportedException>(async () => await service.BeginTurnAsync(new(id, message), client));
        }

        [TestMethod]
        public async Task ExternalStore_WithOnlyOriginalMembers_RemainsUsableWithoutJournalCapabilities()
        {
            IConversationStore store = new Chat.FakeStore(null);
            Assert.IsNull(await store.GetConversationMetadataAsync(Guid.NewGuid()));
            Assert.IsFalse(store is IJournaledConversationCommitStore);
            Assert.IsFalse(store is IToolExecutionJournalStore);
            Assert.Throws<NotSupportedException>(() => JournaledConversationCapabilities.RequireAtomicCommit(store));
        }

        [TestMethod]
        public void ConversationService_PreservesOriginalPublicConstructorExactly()
        {
            Type[] parameters = [typeof(IConversationStore), typeof(TimeProvider), typeof(IServiceScopeFactory),
                typeof(ILogger<ConversationService>), typeof(ISummarizer), typeof(IChatContextBuilder)];
            ConstructorInfo constructor = typeof(ConversationService).GetConstructor(parameters)!;
            Assert.IsNotNull(constructor);
            Assert.HasCount(1, typeof(ConversationService).GetConstructors());
            Assert.IsTrue(constructor.GetParameters()[4].HasDefaultValue);
            Assert.IsTrue(constructor.GetParameters()[5].HasDefaultValue);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CustomStore_AutomaticOptInRequiresCapabilityBeforeModelWork(bool enabled)
        {
            var store = new Chat.InMemoryConversationStore(TimeProvider.System);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConversationStore>(store);
            services.AddSingleton(new ToolExecutionJournalOptions { Enabled = enabled });
            services.AddConversations();
            await using ServiceProvider provider = services.BuildServiceProvider();
            IConversationService service = provider.GetRequiredService<IConversationService>();
            using var client = new Chat.FakeChatClient().RespondWith(new ChatResponse(new ChatMessage(ChatRole.Assistant, "answer")));
            if (enabled)
            {
                await Assert.ThrowsAsync<NotSupportedException>(() => service.CreateConversationAsync(client, new(ChatRole.User, "question")));
                Assert.AreEqual(0, client.CallCount);
            }
            else
            {
                Guid id = await service.CreateConversationAsync(client, new(ChatRole.User, "question"));
                Assert.HasCount(2, (await store.GetConversationAsync(id))!.Messages);
                Assert.AreEqual(1, client.CallCount);
            }
            Guid empty = await service.CreateConversationAsync(null, null);
            Assert.HasCount(0, (await store.GetConversationAsync(empty))!.Messages);
        }

        [TestMethod]
        public async Task CustomStore_ExplicitManualTurnRequiresAtomicCapabilityEvenWhenAutomaticJournalingIsDisabled()
        {
            using var client = new Chat.FakeChatClient();
            using var harness = Chat.ConversationServiceHarness.Create(withSummarizer: false);
            await Assert.ThrowsAsync<NotSupportedException>(() => harness.Service.BeginTurnAsync(new(null, new(ChatRole.User, "question")), client));
            Assert.AreEqual(0, client.CallCount);
        }

        [TestMethod]
        public void AtomicCapability_RequiresExactJournalInstance()
        {
            var journal = new Mock<IToolExecutionJournalStore>().Object;
            var unrelated = new Mock<IToolExecutionJournalStore>().Object;
            var mock = new Mock<IConversationStore>();
            mock.As<IJournaledConversationCommitStore>().SetupGet(c => c.JournalStore).Returns(journal);
            var store = mock.Object;
            Assert.AreSame((IJournaledConversationCommitStore)store, JournaledConversationCapabilities.RequireAtomicCommit(store));
            Assert.AreSame((IJournaledConversationCommitStore)store, JournaledConversationCapabilities.RequireAtomicCommit(store, journal));
            Assert.Throws<ArgumentException>(() => JournaledConversationCapabilities.RequireAtomicCommit(store, unrelated));
            Assert.IsTrue(mock.Invocations.All(i => i.Method.Name == "get_JournalStore"));
        }

        [TestMethod]
        public void TurnRequest_RejectsInvalidMessageIdsAndImplicitMoves()
        {
            var request = new ConversationTurnRequest(null, new(ChatRole.User, "hello"), Path: "/new/folder");
            request.Validate();
            Assert.Throws<ArgumentException>(() => (request with { ConversationId = Guid.Empty }).Validate());
            Assert.Throws<ArgumentException>(() => (request with { ConversationId = Guid.NewGuid() }).Validate());
            Assert.Throws<ArgumentNullException>(() => (request with { UserMessage = null! }).Validate());
            Assert.Throws<ArgumentException>(() => (request with { Path = "/a/../b" }).Validate());
            (request with { ConversationId = Guid.NewGuid(), Path = ConversationPath.Root }).Validate();
        }

        [TestMethod]
        public void OrphanSelection_ExcludesRawInMemoryUnassociatedAndExistingConversations()
        {
            var request = new OrphanedJournalPurgeRequest();
            var orphan = Turn(ExecutionPersistenceMode.ConversationStore, ExecutionTurnStatus.Interrupted);
            Assert.IsTrue(request.CanPurge(orphan, conversationExists: false));
            Assert.IsFalse(request.CanPurge(orphan, conversationExists: true));
            Assert.IsFalse(request.CanPurge(orphan with { PersistenceMode = ExecutionPersistenceMode.Raw }, false));
            Assert.IsFalse(request.CanPurge(orphan with { PersistenceMode = ExecutionPersistenceMode.InMemory }, false));
            Assert.IsFalse(request.CanPurge(orphan with { Identity = JournaledTurnIdentity.Create() }, false));
            Assert.IsFalse(request.CanPurge(orphan with { CreatedAt = Now.AddYears(-20), Status = ExecutionTurnStatus.Active }, false));
        }

        [TestMethod]
        public void ExplicitOrphanSweep_SelectsAllEligibleUnreviewedEvidence_SkipsActiveUnlessRequested()
        {
            var turns = new[]
            {
                Turn(ExecutionPersistenceMode.ConversationStore, ExecutionTurnStatus.Interrupted),
                Turn(ExecutionPersistenceMode.ConversationStore, ExecutionTurnStatus.Completed),
                Turn(ExecutionPersistenceMode.ConversationStore, ExecutionTurnStatus.Active),
                Turn(ExecutionPersistenceMode.Raw, ExecutionTurnStatus.Interrupted),
                Turn(ExecutionPersistenceMode.InMemory, ExecutionTurnStatus.Completed),
            };
            var request = new OrphanedJournalPurgeRequest();
            Assert.AreEqual(2, turns.Count(t => request.CanPurge(t, false)));
            Assert.AreEqual(1, turns.Count(t => request.IsCandidate(t, false) && !request.CanPurge(t, false)));
            Assert.AreEqual(3, turns.Count(t => (request with { AllowActiveTurns = true }).CanPurge(t, false)));
            Assert.IsTrue(turns.All(t => t.Acknowledgement is null));
            // Selection is read-only; it neither interrupts Active nor modifies evidence/history.
            Assert.AreEqual(ExecutionTurnStatus.Active, turns[2].Status);
        }

        [TestMethod]
        public void OrphanCutoff_IsStrictAndComparedAsUtcInstant()
        {
            var orphan = Turn(ExecutionPersistenceMode.ConversationStore, ExecutionTurnStatus.Interrupted);
            var equal = new OrphanedJournalPurgeRequest(CreatedBefore: Now.ToOffset(TimeSpan.FromHours(-8)));
            Assert.IsFalse(equal.CanPurge(orphan, false));
            Assert.IsTrue((equal with { CreatedBefore = Now.AddTicks(1) }).CanPurge(orphan, false));
            Assert.IsFalse((equal with { CreatedBefore = Now.AddTicks(-1) }).CanPurge(orphan, false));
        }

        [TestMethod]
        public void PostCommitAndAmbiguousCommitFailures_AreDistinguishableFromUnfinishedTurns()
        {
            var turn = Turn(ExecutionPersistenceMode.ConversationStore, ExecutionTurnStatus.Completed);
            var original = new InvalidOperationException("usage failed");
            var failure = new JournaledConversationPostCommitException(turn.Identity.TurnId, turn.Identity.ConversationId!.Value, [], original);
            Assert.IsTrue(failure.HistoryCommitted);
            Assert.AreSame(original, failure.InnerException);
            var ambiguity = new JournaledConversationCommitException(turn.Identity.TurnId, failure.ConversationId, true, original);
            Assert.IsTrue(ambiguity.CommitMayHaveSucceeded);
            Assert.AreEqual(ExecutionTurnStatus.Completed, turn.Status);
            var result = new ConversationTurnCommitResult(turn, failure.ConversationId, [], [new("usage", new("Error", "usage failed"))]);
            Assert.AreEqual(ExecutionTurnStatus.Completed, result.CompletedTurn.Status);
            Assert.AreEqual("usage", result.Diagnostics.Single().Stage);
        }

        [TestMethod]
        public void Dependencies_KeepExecutionAbstractionsAndCoreIndependentOfConversationAndStorage()
        {
            Assembly abstractions = typeof(IToolExecutionJournalStore).Assembly;
            Assembly core = typeof(StreamingFunctionCallAccumulator).Assembly;
            string[] forbidden = ["Simulacrum.AI", "Simulacrum.AI.Storage.Sqlite", "Microsoft.EntityFrameworkCore", "Microsoft.Data.Sqlite"];
            foreach (Assembly assembly in new[] { abstractions, core })
            {
                Assert.IsFalse(assembly.GetReferencedAssemblies().Any(a => forbidden.Any(f => a.Name == f ||
                    f.StartsWith("Microsoft.", StringComparison.Ordinal) && a.Name!.StartsWith(f + ".", StringComparison.Ordinal))));
            }

            Assert.AreEqual("Simulacrum.AI.Abstractions", abstractions.GetName().Name);
            Assert.AreNotEqual(typeof(IConversationTurn).Assembly, abstractions);
        }

        [TestMethod]
        public void JournalPort_AllMethodsHaveFinalOptionalCancellation_ConversationStorePortIsSeparate()
        {
            foreach (MethodInfo method in typeof(IToolExecutionJournalStore).GetMethods())
            {
                ParameterInfo last = method.GetParameters()[^1];
                Assert.AreEqual(typeof(CancellationToken), last.ParameterType);
                Assert.IsTrue(last.HasDefaultValue);
            }

            Assert.IsFalse(typeof(IConversationStore).IsAssignableFrom(typeof(IJournaledConversationCommitStore)));
            Assert.IsFalse(typeof(IToolExecutionJournalStore).IsAssignableFrom(typeof(IJournaledConversationCommitStore)));
            Assert.IsFalse(typeof(IConversationStore).IsAssignableFrom(typeof(IJournalOrphanMaintenanceStore)));
            Assert.IsTrue(typeof(IAsyncDisposable).IsAssignableFrom(typeof(IConversationTurn)));
        }

        private static ExecutionTurnRecord Turn(ExecutionPersistenceMode mode, ExecutionTurnStatus status)
            => new(JournaledTurnIdentity.Create(Guid.NewGuid()), mode, status, 0, 0, Now, Now,
                status == ExecutionTurnStatus.Completed ? Now : null, [new(1, 0, Now, [], [], [])]);

        /// <summary>Deliberately contains only the public members that existed before Phase 01.</summary>
        private sealed class LegacyService : IConversationService
        {
            public event EventHandler<ConversationRenamedEventArgs>? ConversationRenamed { add { } remove { } }
            public Task<IReadOnlyList<ChatResponse>> CompleteAsync(Guid conversationId, IChatClient client, ChatMessage userMessage,
                ChatOptions? options = null, CancellationToken cancellationToken = default)
                => Task.FromResult<IReadOnlyList<ChatResponse>>([new(new ChatMessage(ChatRole.Assistant, "legacy"))]);
            public async IAsyncEnumerable<ChatResponseUpdate> CompleteStreamingAsync(Guid conversationId, IChatClient client,
                ChatMessage userMessage, ChatOptions? options = null,
                [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                await Task.CompletedTask;
                yield return new(ChatRole.Assistant, "legacy stream");
            }

            public Task<Guid> CreateConversationAsync(IChatClient? client, ChatMessage? initialMessage,
                ChatOptions? options = null, string path = ConversationPath.Root, CancellationToken cancellationToken = default)
                => Task.FromResult(Guid.NewGuid());
        }
    }
}
