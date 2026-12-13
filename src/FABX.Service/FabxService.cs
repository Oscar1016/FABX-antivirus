using System.ServiceProcess;
using Fabx.Core.Engine;
using Fabx.Core.Processes;
using Fabx.Core.Watching;

namespace Fabx.Service
{
    /// <summary>The Windows service: runs the engine as SYSTEM. Stopping it leaves frozen processes frozen.</summary>
    internal sealed class FabxService : ServiceBase
    {
        public const string Name = "FABX";

        private RunningFabx? _running;

        public FabxService()
        {
            ServiceName = Name;
            CanStop = true;
            CanShutdown = true;
            CanPauseAndContinue = false;
        }

        protected override void OnStart(string[] args) =>
            _running = EngineHost.Start(EngineHost.DefaultConfigPath, ServiceDirectories.DefaultStateDirectory,
                FileOpenWatcher.DefaultSessionName, ProcessStartWatcher.DefaultSessionName);

        protected override void OnStop()
        {
            _running?.Dispose();
            _running = null;
        }

        protected override void OnShutdown() => OnStop();
    }
}
