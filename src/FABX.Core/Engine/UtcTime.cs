using System;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// Every date in the status and history views is UTC kind: an unspecified <c>DateTime.MinValue</c> cannot be written as JSON
    /// in time zones east of UTC, and the pipe would fail to send the whole status.
    /// </summary>
    internal static class UtcTime
    {
        public static readonly DateTime Min = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc);

        public static DateTime Of(DateTime value) =>
            value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}
