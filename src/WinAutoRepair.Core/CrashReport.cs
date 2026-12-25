using System;
using System.Diagnostics;

namespace WinAutoRepair.Core
{
    /// <summary>
    /// The last lines of a service that an error nobody caught is ending. Windows starts the service again after a minute
    /// (the recovery options that the installer sets), and a run that was in progress is then recorded as failed.
    /// </summary>
    public static class CrashReport
    {
        public static void Write(IWarLogger log, Exception error)
        {
            string details = error?.ToString() ?? "No details are available.";
            try { log.Write("Service", $"The service ends because of an unexpected error. Windows starts it again in a minute. {details}", WarLogSeverity.Error); }
            catch { }
            try
            {
                log.WriteEvent(WarConstants.EventServiceCrashed,
                    $"WinAutoRepair {WarConstants.Version}: the service ended because of an unexpected error. Windows starts it again in a minute.{Environment.NewLine}{details}",
                    EventLogEntryType.Error);
            }
            catch { }
        }
    }
}
