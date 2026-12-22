using System;
using System.IO;
using System.Linq;
using System.Threading;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Ipc;
using Fabx.Core.Localization;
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
            var trusted = trustedClients is not null ? TrustedFolder.OfTest(trustedClients) : TrustedFolder.OfService(null, message => Report(history, message));
            var engine = new FabxEngine(loaded.Config, new StateStore(directory), new DefaultEngineActions(history, network, Path.Combine(directory, ServiceDirectories.QuarantineFolderName)),
                new EngineOptions(fileSession, processSession, UserProfiles.Enumerate(), loaded.Error, onlyDescendantsOf, trusted.IsOwnProgram));
            try { engine.Start(); }
            catch { engine.Dispose(); throw; }
            var stopping = new CancellationTokenSource();
            var stopToken = stopping.Token;   // read once: the source is disposed with the service
            try
            {
                var server = new FabxPipeServer(PipeNames.Main,
                    (request, peer, level) => PipeHandler.Handle(engine, history, request, peer, level, stopToken),
                    trusted.Level, message => Report(history, message), ElevatedCheck(trustedClients, history));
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
                var found = offenders.Count == 1 && offenders[0] == Reasons.ModulesUnreadable.With().Es
                    ? (object)Reasons.ModulesUnreadable.With() : string.Join("; ", offenders.Take(2));
                Report(history, Reasons.ForeignCodeFound.With(Reasons.ForeignCode.With(), found));
                return ModuleCheck.Refusal;
            };
        }

        private static void Report(History history, ReasonText message)
        {
            try { history.Append(new EngineAlert(Verdict.AlertOnly, message, null, null, DateTime.UtcNow)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a full disk must not stop the protection */ }
        }
    }
}
