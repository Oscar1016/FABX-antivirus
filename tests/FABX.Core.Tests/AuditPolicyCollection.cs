using Xunit;

namespace Fabx.Core.Tests
{
    /// <summary>Tests that change the system audit policy must never run at the same time.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class AuditPolicyCollection
    {
        public const string Name = "System audit policy";
    }
}
