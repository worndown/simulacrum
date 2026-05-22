using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ModelContextProtocol.Client;

namespace Simulacrum.AI.Utilities
{
    /// <summary>
    /// Controls local MCP server. Requirements for the local MCP server executable are:
    /// 1) Must allow specifying port via "--port {number}" parameter.
    /// 2) Must expose POST http://localhost:{port}/shutdown endpoint for graceful shutdown.
    /// </summary>
    public class LocalMcpServer : IAsyncDisposable
    {
        private readonly TimeSpan startupTimeout = TimeSpan.FromSeconds(30);
        private readonly TimeSpan shutdownTimeout = TimeSpan.FromSeconds(15);
        private Process? process;

        /// <summary>
        /// Gets MCP server executable path.
        /// </summary>
        public string Executable { get; private set; } = string.Empty;

        /// <summary>
        /// Get local MCP port.
        /// </summary>
        public int Port { get; private set; }

        /// <summary>
        /// Returns value indicating server is running.
        /// </summary>
        public bool IsRunning => this.process is { HasExited: false };

        /// <summary>
        /// Disposes this instance asynchronously.
        /// </summary>
        /// <returns>Task representing async operation.</returns>
        public async ValueTask DisposeAsync() => await this.StopAsync();

        /// <summary>
        /// Starts local MCP server asynchronously.
        /// </summary>
        /// <param name="executable">Path to local MCP server executable.</param>
        /// <param name="port">Local port MCP server listens on.</param>
        /// <returns>true if server started successfully; otherwise false.</returns>
        public async Task<bool> StartAsync(string executable, int port)
        {
            if (this.IsRunning)
            {
                return true;
            }

            this.Executable = executable;
            this.Port = port;

            // Basic validation/permission check.
            // Port must be available AND the current user must be allowed to bind to it.
            if (!IsPortFree(this.Port))
            {
                // We might end up here if previous application run failed to shut down MCP server.
                // The process is still running and preventing us binding to this port.
                // We will try to shut down this server, before giving up.
                await this.TryEndProcessAsync();

                // Now try one more time and bail out if the port is still not available to us.
                if (!IsPortFree(this.Port))
                {
                    return false;
                }
            }

            // Spin the process up
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = this.Executable,
                Arguments = $"--port {this.Port}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            this.process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!this.process.Start())
            {
                this.process.Dispose();
                return false;
            }

            // Wait until the port starts accepting connections (or the process dies, or we hit time-out).
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.Elapsed < this.startupTimeout)
            {
                if (this.process.HasExited)
                {
                    // Crashed during boot?
                    return false;
                }

                if (await this.IsPortOpenAsync(this.Port))
                {
                    // We are up and running
                    return true;
                }
            }

            // We timed-out – kill whatever was started.
            await this.KillProcessAsync(this.process);
            return false;
        }

        /// <summary>
        /// Stops local MCP server asynchronously.
        /// </summary>
        /// <returns>Task representing async operation.</returns>
        public async Task StopAsync()
        {
            if (this.process is null || this.process.HasExited)
            {
                this.process = null;
                return;
            }

            // Ask the server to shut itself down gracefully.
            // Requires the server to expose POST http://localhost:{port}/shutdown
            bool graceful = await this.SendShutdownRequestAsync();

            // Give it a little time to exit on its own.
            if (graceful)
            {
                try
                {
                    using CancellationTokenSource cts = new CancellationTokenSource(this.shutdownTimeout);
                    await this.process.WaitForExitAsync(cts.Token);
                }
                catch (TaskCanceledException)
                {
                    // Still alive
                }
            }

            // Force kill if necessary.
            if (!this.process.HasExited)
            {
                await this.KillProcessAsync(this.process).ConfigureAwait(false);
            }

            this.process = null;
        }

        /// <summary>
        /// Creates MCP client for the server.
        /// </summary>
        /// <returns>Client for the local MCP server.</returns>
        public async Task<McpClient> CreateClientAsync()
        {
            if (!this.IsRunning)
            {
                throw new InvalidOperationException("Local MCP server is not running.");
            }

            HttpClientTransportOptions transportOptions = new HttpClientTransportOptions
            {
                Endpoint = new Uri($"http://localhost:{this.Port}")
            };

            HttpClientTransport clientTransport = new HttpClientTransport(transportOptions);
            McpClient client = await McpClient.CreateAsync(clientTransport);
            await client.PingAsync();
            return client;
        }

        /// <summary>
        /// Tries to invoke shutdown endpoint.
        /// </summary>
        /// <returns>true if shutdown request was accepted; otherwise, false.</returns>
        private async Task<bool> SendShutdownRequestAsync()
        {
            try
            {
                using HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                HttpResponseMessage resp = await http.PostAsync($"http://localhost:{this.Port}/shutdown", null).ConfigureAwait(false);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
            }

            return false;
        }

        /// <summary>
        /// Tries to identify and end local MCP process.
        /// </summary>
        /// <returns>Task representing async operation.</returns>
        private async Task TryEndProcessAsync()
        {
            using (Process? mcpProcess = this.GetLocalMcpProcess())
            {
                if (mcpProcess is null)
                {
                    return;
                }

                // We found the process. Try invoking shutdown endpoint,
                // hoping we still have the same port in the config.
                if (await this.SendShutdownRequestAsync())
                {
                    try
                    {
                        using CancellationTokenSource cts = new CancellationTokenSource(this.shutdownTimeout);
                        await mcpProcess.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                    }
                    catch (TaskCanceledException)
                    {
                        // Still alive
                    }
                }
                else
                {
                    await this.KillProcessAsync(mcpProcess);
                }
            }
        }

        /// <summary>
        /// Gets local MCP process.
        /// </summary>
        /// <returns>Process handle or null if not found.</returns>
        private Process? GetLocalMcpProcess()
        {
            Process? mcpProc = null;
            string targetProcName = Path.GetFileNameWithoutExtension(this.Executable);
            foreach (Process proc in Process.GetProcesses())
            {
                try
                {
                    // We are not trying to proc.MainModule since it is not available for many processes, ours included.
                    if (proc.ProcessName.Contains(targetProcName, StringComparison.OrdinalIgnoreCase))
                    {
                        mcpProc = proc;
                        break;
                    }
                }
                catch
                {
                    // Ignore processes we cannot access
                }
            }

            return mcpProc;
        }

        /// <summary>
        /// Checks if local port is free.
        /// </summary>
        /// <param name="port">Port number.</param>
        /// <returns>true if port is free; otherwise, false.</returns>
        private static bool IsPortFree(int port)
        {
            TcpListener? probe = null;

            try
            {
                probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start(); // succeeds == port free + we have rights
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
            finally
            {
                probe?.Stop();
            }
        }

        /// <summary>
        /// Checks if local port is open asynchronously.
        /// </summary>
        /// <param name="port">Port number.</param>
        /// <returns>true if port is open; otherwise, false.</returns>
        private async Task<bool> IsPortOpenAsync(int port)
        {
            try
            {
                using TcpClient client = new TcpClient();
                using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Kills process asynchronously.
        /// </summary>
        /// <param name="p">Process to kill.</param>
        /// <returns>Task representing async operation.</returns>
        private async Task KillProcessAsync(Process p)
        {
            try
            {
                p.Kill(true);
                using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch
            {
                /* best effort */
            }
        }
    }
}
