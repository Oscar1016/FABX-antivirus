using System;
using System.IO;
using Fabx.Core.Config;
using Fabx.Core.Engine;
using Fabx.Core.State;

namespace Fabx.Service
{
    /// <summary>Builds and starts the engine the same way for the service and for console mode.</summary>
    internal static class EngineHost
    {
        public static string DefaultConfigPath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "fabx.json");

        public static FabxEngine Start(string configPath, string stateDirectory, string fileSession, string processSession)
        {
            var directory = ServiceDirectories.EnsureStateDirectory(stateDirectory);
            var loaded = ConfigLoader.Load(configPath);
            var engine = new FabxEngine(loaded.Config, new StateStore(directory), new DefaultEngineActions(new History(directory)),
                new EngineOptions(fileSession, processSession, UserProfiles.Enumerate(), loaded.Error));
            try { engine.Start(); }
            catch { engine.Dispose(); throw; }
            return engine;
        }
    }
}
