using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalCrashTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(CrashBoundary.BeforeCheckpointCommit, false)]
    [DataRow(CrashBoundary.AfterCheckpointCommit, false)]
    [DataRow(CrashBoundary.AfterExternalEffect, false)]
    [DataRow(CrashBoundary.BeforeOutcomeCommit, false)]
    [DataRow(CrashBoundary.AfterOutcomeCommit, false)]
    [DataRow(CrashBoundary.BeforeAtomicCommit, false)]
    [DataRow(CrashBoundary.BeforeAtomicCommit, true)]
    [DataRow(CrashBoundary.AfterAtomicCommit, false)]
    [DataRow(CrashBoundary.AfterAtomicCommit, true)]
    [DataRow(CrashBoundary.DuringStream, false)]
    public async Task ForcedTermination_ReopensConservativeEvidenceWithoutReplay(CrashBoundary boundary, bool append)
    {
        string path = this.NewDbPath();
        try
        {
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
            await using RunningScenario scenario = await RunningScenario.StartAsync(path, boundary, append, deadline.Token);
            await scenario.KillAsync();
            Assert.AreNotEqual(0, scenario.ExitCode, "The child must be forcibly terminated, not exit through scope cleanup.");
            CrashInspection first = await InspectAsync(path, deadline.Token);
            CrashInspection second = await InspectAsync(path, deadline.Token);
            Assert.AreEqual(first.DurableRows, second.DurableRows, "Restart/query must not rewrite ownership, status, history or evidence.");
            CollectionAssert.AreEqual(first.Effects, second.Effects, "Neither restart nor repeated review may replay a tool.");
            Assert.AreEqual("old-live-child-owner", second.OwnerId);
            Assert.IsNotNull(second.ConversationId);
            Assert.AreEqual(0, second.UsageCount);

            bool completed = boundary == CrashBoundary.AfterAtomicCommit;
            bool returned = boundary is CrashBoundary.AfterOutcomeCommit or CrashBoundary.BeforeAtomicCommit or CrashBoundary.AfterAtomicCommit or CrashBoundary.DuringStream;
            bool effect = boundary is not (CrashBoundary.BeforeCheckpointCommit or CrashBoundary.AfterCheckpointCommit);
            Assert.HasCount(effect ? 1 : 0, second.Effects);
            Assert.AreEqual(completed ? "Completed" : "Active", second.Status);
            Assert.AreEqual(completed || append ? 3 : 1, second.FolderCount, "Failed creation must not retain folders written by its atomic transaction.");
            Assert.AreEqual(completed || append ? 1 : 0, second.ConversationCount);
            Assert.AreEqual(completed ? 4 : 0, second.MessageCount);
            Assert.AreEqual(completed ? 1 : 0, second.SearchCount);
            Assert.AreEqual(completed ? 1 : 0, second.RawSearchCount);
            Assert.HasCount(boundary == CrashBoundary.BeforeCheckpointCommit ? 0 : 1, second.Observations);
            if (second.Observations.Length != 0)
            {
                Assert.AreEqual(returned ? "Returned" : "OutcomeUnknown", second.Observations.Single());
                Assert.AreEqual(returned ? "durable-result" : null, second.Results.Single());
                if (!returned)
                {
                    StringAssert.Contains(second.Advisories.Single()!, "may");
                }
            }

            if (boundary == CrashBoundary.DuringStream)
            {
                Assert.IsFalse(second.SnapshotText.Any(t => t.Contains("lostafterboundaryneedle", StringComparison.Ordinal)));
                Assert.IsTrue(second.PartialUpdateCounts.All(c => c == 0), "Only the previous durable boundary is guaranteed after a kill.");
                Assert.IsTrue(second.StreamCompleted.All(c => !c));
            }

            await AssertForeignKeysAsync(path);
        }
        finally
        {
            File.Delete(path + ".effects");
        }
    }

    [TestMethod]
    public async Task LiveOldOwner_SeparateProcessReviewDoesNotCancelStealOrDispatch()
    {
        string path = this.NewDbPath();
        try
        {
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
            await using RunningScenario scenario = await RunningScenario.StartAsync(path, CrashBoundary.AfterExternalEffect, false, deadline.Token);
            CrashInspection first = await InspectAsync(path, deadline.Token);
            CrashInspection second = await InspectAsync(path, deadline.Token);
            Assert.IsFalse(scenario.HasExited, "The live tool remains owned and gated during review from another process.");
            Assert.AreEqual(first.DurableRows, second.DurableRows);
            CollectionAssert.AreEqual(first.Effects, second.Effects);
            Assert.AreEqual("Active", second.Status);
            Assert.AreEqual("OutcomeUnknown", second.Observations.Single());
            Assert.AreEqual("old-live-child-owner", second.OwnerId);
            await scenario.ReleaseAsync(deadline.Token);
            Assert.AreEqual(0, scenario.ExitCode);
            CrashInspection completed = await InspectAsync(path, deadline.Token);
            Assert.AreEqual("Completed", completed.Status);
            Assert.AreEqual("Returned", completed.Observations.Single());
            Assert.AreEqual(4, completed.MessageCount);
            CollectionAssert.AreEqual(first.Effects, completed.Effects, "The original invocation finishes exactly once after release.");
        }
        finally
        {
            File.Delete(path + ".effects");
        }
    }

    private static Process Start(params string[] arguments)
    {
        string harness = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "JournalCrashHarness.path")).Trim();
        ProcessStartInfo start = new("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(harness);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start) ?? throw new InvalidOperationException("Could not start the journal crash harness.");
    }

    private static async Task<CrashInspection> InspectAsync(string path, CancellationToken cancellationToken)
    {
        using Process process = Start("inspect", path);
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> errors = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            Assert.AreEqual(0, process.ExitCode, await errors);
            return JsonSerializer.Deserialize<CrashInspection>(await output)!;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private sealed class RunningScenario : IAsyncDisposable
    {
        private readonly Task<string> errors;
        private readonly Task<string> output;
        private readonly NamedPipeServerStream pipe;
        private readonly Process process;
        private readonly StreamReader reader;
        private StreamWriter? writer;

        private RunningScenario(Process process, NamedPipeServerStream pipe)
        {
            this.process = process;
            this.pipe = pipe;
            this.reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            this.errors = process.StandardError.ReadToEndAsync();
            this.output = process.StandardOutput.ReadToEndAsync();
        }

        public int ExitCode => this.process.ExitCode;
        public bool HasExited => this.process.HasExited;

        public async ValueTask DisposeAsync()
        {
            await this.KillAsync();
            await this.errors;
            await this.output;
            this.writer?.Dispose();
            this.reader.Dispose();
            await this.pipe.DisposeAsync();
            this.process.Dispose();
        }

        public static async Task<RunningScenario> StartAsync(string path, CrashBoundary boundary, bool append, CancellationToken cancellationToken)
        {
            string name = $"sim-journal-{Guid.NewGuid():N}";
            NamedPipeServerStream pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            RunningScenario scenario = new(Start("run", path, boundary.ToString(), name, append.ToString()), pipe);
            try
            {
                Task connected = pipe.WaitForConnectionAsync(cancellationToken);
                Task exited = scenario.process.WaitForExitAsync(cancellationToken);
                if (await Task.WhenAny(connected, exited) == exited)
                {
                    Assert.Fail($"Child exited before connecting: {await scenario.errors}");
                }

                await connected;
                scenario.writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                string? signal = await scenario.reader.ReadLineAsync(cancellationToken);
                Assert.AreEqual(boundary.ToString(), signal, $"Unexpected child signal. {(scenario.HasExited ? await scenario.errors : "")}");
                return scenario;
            }
            catch
            {
                await scenario.DisposeAsync();
                throw;
            }
        }

        public async Task KillAsync()
        {
            if (!this.process.HasExited)
            {
                this.process.Kill(entireProcessTree: true);
            }

            await this.process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        public async Task ReleaseAsync(CancellationToken cancellationToken)
        {
            await this.writer!.WriteLineAsync("release");
            Assert.AreEqual("completed", await this.reader.ReadLineAsync(cancellationToken));
            await this.process.WaitForExitAsync(cancellationToken);
            Assert.AreEqual(0, this.ExitCode, await this.errors);
        }
    }
}