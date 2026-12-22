using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace System.Runtime.CompilerServices
{
    // Lets [ModuleInitializer] compile on net481.
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
}

namespace Fabx.Ui.Tests
{
    /// <summary>
    /// An error inside a window (a paint, a layout, a message) fails its test instead of stopping it on WinForms' "unhandled
    /// exception" dialog. Set for the whole process, before any window exists.
    /// </summary>
    internal static class NoDialogs
    {
        [ModuleInitializer]
        internal static void Initialize() => Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: false);
    }
}
