using System.Globalization;
using System.Security.Principal;
using Xunit;

namespace Fabx.Ui.Tests
{
    /// <summary>The helper's private namespace needs an elevated process: like the other admin tests, this one fails clearly when it is not.</summary>
    public class SingleInstanceTests
    {
        private static bool Elevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        [Fact, Trait("Category", "RequiresAdmin")]
        public void Only_the_first_helper_acquires_and_the_next_one_can_after_it_ends()
        {
            if (!Elevated()) throw new System.InvalidOperationException("Run elevated: this test needs administrator rights");   // the namespace boundary is the Administrators group
            var texts = Texts.For(new CultureInfo("en"));
            using var first = SingleInstance.Acquire(texts);
            Assert.True(first.Acquired);
            using (var second = SingleInstance.Acquire(texts))
                Assert.False(second.Acquired);
            // The second one ending does not free the first one's hold.
            using (var again = SingleInstance.Acquire(texts))
                Assert.False(again.Acquired);
            first.Dispose();
            using var third = SingleInstance.Acquire(texts);
            Assert.True(third.Acquired);
        }
    }
}
