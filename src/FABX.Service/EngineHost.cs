using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Fabx.Core.Network;
using Fabx.Core.State;

namespace Fabx.Service
{
    /// <summary>The engine and the pipe it serves. Disposing stops the pipe first, then the engine.</summary>
    internal sealed class RunningFabx : IDisposable
    {
        private readonly CancellationTokenSource _stopping;

        /// <param name="stopping">Cancelled first when this is disposed, so a long poll in flight ends before the server waits for it.</param>
        public RunningFabx(FabxEngine engine, FabxPipeServer server, CancellationTokenSource stopping)
        {
            Engine = engine;
            Server = server;
            _stopping = stopping;
        }

        public FabxEngine Engine { get; }
        public FabxPipeServer Server { get; }

        public void Dispose()
        {
            try { _stopping.Cancel(); }
            catch (ObjectDisposedException) { }
            try { Server.Dispose(); }
            finally
            {
                Engine.Dispose();
                _stopping.Dispose();
            }
        }
    }

    /// <summary>Builds and starts the engine and its tray pipe the same way for the service and for console mode.</summary>
    internal static class EngineHost
    {
        /// <summary>How long a check of the trusted folder is reused (the check walks the whole folder).</summary>
        private static readonly TimeSpan FolderCheckLife = TimeSpan.FromSeconds(30);

        public static string DefaultConfigPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "fabx.json");

        /// <param name="firewallGroup">The firewall group of the network quarantine: always "FABX" for the service; tests use their own.</param>
        /// <param name="onlyDescendantsOf">Tests only: FABX acts on nothing but the programs this process starts.</param>
        /// <param name="trustedClients">Tests only: the folder the tray and the helper must be run from, instead of the service's own folder.</param>
        public static RunningFabx Start(string configPath, string stateDirectory, string fileSession, string processSession,
            string firewallGroup = WindowsFirewallQuarantine.DefaultGroup, int? onlyDescendantsOf = null, string? trustedClients = null)
        {
            var network = new WindowsFirewallQuarantine(firewallGroup);
            var directory = ServiceDirectories.EnsureStateDirectory(stateDirectory);
            var loaded = ConfigLoader.Load(configPath);
            var history = new History(directory);
            var engine = new FabxEngine(loaded.Config, new StateStore(directory), new DefaultEngineActions(history, network, Path.Combine(directory, ServiceDirectories.QuarantineFolderName)),
                new EngineOptions(fileSession, processSession, UserProfiles.Enumerate(), loaded.Error, onlyDescendantsOf));
            try { engine.Start(); }
            catch { engine.Dispose(); throw; }
            var stopping = new CancellationTokenSource();
            var stopToken = stopping.Token;   // read once: the source is disposed with the service
            try
            {
                var server = new FabxPipeServer(PipeNames.Main,
                    (request, peer, level) => PipeHandler.Handle(engine, history, request, peer, level, stopToken),
                    LevelFunction(trustedClients, history), message => Report(history, message), ElevatedCheck(trustedClients, history));
                return new RunningFabx(engine, server, stopping);
            }
            catch
            {
                engine.Dispose();
                stopping.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Who may talk to the pipe. A test's trusted folder is taken as it is. Otherwise the folder of this program must be
        /// writable by administrators only; if it is not, nobody is accepted (said once in the history).
        /// </summary>
        private static Func<PeerInfo, PeerLevel> LevelFunction(string? trustedClients, History history)
        {
            // Windows reports image paths with long names: a folder given with 8.3 names would never match.
            if (trustedClients is not null)
            {
                var trusted = FolderAccess.LongPath(Path.GetFullPath(trustedClients));
                return peer => Authorization.LevelOf(peer, trusted);
            }
            var folder = FolderAccess.LongPath(Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory)).TrimEnd('\\', '/');
            var gate = new object();
            var clock = Stopwatch.StartNew();   // monotonic: a changed system clock never keeps an old check alive
            TimeSpan? checkedAt = null;
            var safe = false;
            var said = false;
            return peer =>
            {
                lock (gate)
                {
                    if (checkedAt is not { } at || clock.Elapsed - at > FolderCheckLife)
                    {
                        safe = FolderAccess.OnlyAdminsCanWrite(folder);
                        checkedAt = clock.Elapsed;
                    }
                    if (!safe && !said)
                    {
                        said = true;
                        Report(history, "la bandeja solo se conecta a un FABX instalado en Program Files");
                    }
                    return safe ? Authorization.LevelOf(peer, folder) : PeerLevel.Refused;
                }
            };
        }

        /// <summary>
        /// The helper that asks for approvals must have loaded only code from Windows, Program Files and FABX (a profiler from a user
        /// folder shows up here). A refusal writes the first two offending paths to the history, so it can be explained.
        /// </summary>
        private static Func<PeerInfo, DateTime, string?> ElevatedCheck(string? trustedClients, History history)
        {
            var folder = FolderAccess.LongPath(Path.GetFullPath(trustedClients ?? AppDomain.CurrentDomain.BaseDirectory)).TrimEnd('\\', '/');
            return (peer, accepted) =>
            {
                var offenders = ModuleCheck.Offenders(peer.Pid, folder, accepted);
                if (offenders.Count == 0) return null;
                Report(history, ModuleCheck.Refusal + ": " + string.Join("; ", offenders.Take(2)));
                return ModuleCheck.Refusal;
            };
        }

        private static void Report(History history, string message)
        {
            try { history.Append(new EngineAlert(Verdict.AlertOnly, message, null, null, DateTime.UtcNow)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a full disk must not stop the protection */ }
        }
    }
}
