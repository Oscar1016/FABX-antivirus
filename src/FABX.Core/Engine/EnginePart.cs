using Fabx.Core.Config;
using Fabx.Core.State;

namespace Fabx.Core.Engine
{
    /// <summary>One part of the engine, with one job. What it shares with the others is in the <see cref="EngineCore"/>.</summary>
    internal abstract class EnginePart
    {
        protected readonly EngineCore _core;
        protected readonly object _gate;
        protected readonly FabxState _state;
        protected readonly KnownProcesses _known;
        protected readonly FabxConfig _config;
        protected readonly EngineOptions _options;
        protected readonly SafeActions _act;

        protected EnginePart(EngineCore core)
        {
            _core = core;
            _gate = core.Gate;
            _state = core.State;
            _known = core.Known;
            _config = core.Config;
            _options = core.Options;
            _act = core.Act;
        }

        /// <summary>Under the gate.</summary>
        protected void Save() => _core.Save();
        /// <summary>Not under the gate: waits for the disk.</summary>
        protected void Flush() => _core.Flush();
        protected void Bump() => _core.Changes.Bump();
        protected void SafeAlert(EngineAlert alert) => _core.Alert(alert);
    }
}
