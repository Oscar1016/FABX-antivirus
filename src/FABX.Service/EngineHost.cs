using System;
using System.IO;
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
        public RunningFabx(FabxEngine engine, FabxPipeServer server)
        {
            Engine = engine;
            Server = server;
        }

        public FabxEngine Engine { get; }
        public FabxPipeServer Server { get; }

        public void Dispose()
        {
            try { Server.Dispose(); }
            finally { Engine.Dispose(); }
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
            try
            {
                var server = new FabxPipeServer(PipeNames.Main,
                    (request, peer, level) => PipeHandler.Handle(engine, history, request, peer, level),
                    LevelFunction(trustedClients, history), message => Report(history, message));
                return new RunningFabx(engine, server);
            }
            catch { engine.Dispose(); throw; }
        }

        /// <summary>
        /// Who may talk to the pipe. A test's trusted folder is taken as it is. Otherwise the folder of this program must be
        /// writable by administrators only; if it is not, nobody is accepted (said once in the history).
        /// </summary>
        private static Func<PeerInfo, PeerLevel> LevelFunction(string? trustedClients, History history)
        {
            if (trustedClients is not null) return peer => Authorization.LevelOf(peer, trustedClients);
            var folder = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\', '/');
            var gate = new object();
            var checkedUtc = DateTime.MinValue;
            var safe = false;
            var said = false;
            return peer =>
            {
                lock (gate)
                {
                    if (DateTime.UtcNow - checkedUtc > FolderCheckLife)
                    {
                        safe = FolderAccess.OnlyAdminsCanWrite(folder);
                        checkedUtc = DateTime.UtcNow;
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

        private static void Report(History history, string message)
        {
            try { history.Append(new EngineAlert(Verdict.AlertOnly, message, null, null, DateTime.UtcNow)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a full disk must not stop the protection */ }
        }
    }
}
