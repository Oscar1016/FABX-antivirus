using System;
using System.IO;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.Network;
using Fabx.Core.State;

namespace Fabx.Service
{
    /// <summary>Builds and starts the engine the same way for the service and for console mode.</summary>
    internal static class EngineHost
    {
        public static string DefaultConfigPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "fabx.json");

        /// <param name="firewallGroup">The firewall group of the network quarantine: always "FABX" for the service; tests use their own.</param>
        /// <param name="onlyDescendantsOf">Tests only: FABX acts on nothing but the programs this process starts.</param>
        public static FabxEngine Start(string configPath, string stateDirectory, string fileSession, string processSession,
            string firewallGroup = WindowsFirewallQuarantine.DefaultGroup, int? onlyDescendantsOf = null)
        {
            var network = new WindowsFirewallQuarantine(firewallGroup);
            var directory = ServiceDirectories.EnsureStateDirectory(stateDirectory);
            var loaded = ConfigLoader.Load(configPath);
            var engine = new FabxEngine(loaded.Config, new StateStore(directory), new DefaultEngineActions(new History(directory), network, Path.Combine(directory, ServiceDirectories.QuarantineFolderName)),
                new EngineOptions(fileSession, processSession, UserProfiles.Enumerate(), loaded.Error, onlyDescendantsOf));
            try { engine.Start(); }
            catch { engine.Dispose(); throw; }
            return engine;
        }
    }
}
