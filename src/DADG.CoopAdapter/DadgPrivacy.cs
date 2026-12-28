using System;
using System.Text.RegularExpressions;

namespace DADG.CoopAdapter
{
    /// <summary>
    /// Central output policy for the adapter. Normal logs are aggregate operational
    /// messages only. Detailed probes are opt-in through DADG_COOP_DIAG=1 and still
    /// pass through the same redaction before reaching disk.
    /// </summary>
    internal static class DadgPrivacy
    {
        private static readonly Regex WindowsPath = new Regex(
            @"[A-Za-z]:\\[^\s""'<>|,;\)\]]+", RegexOptions.Compiled);

        private static readonly Regex CoordinatePair = new Regex(
            @"-?\d+(?:\.\d+)?\s*,\s*-?\d+(?:\.\d+)?(?:\s*;\s*(?:True|False))?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex DecimalValue = new Regex(
            @"-?\d+\.\d+", RegexOptions.Compiled);

        internal static bool DiagnosticsEnabled
        {
            get { return string.Equals(Environment.GetEnvironmentVariable("DADG_COOP_DIAG"), "1", StringComparison.Ordinal); }
        }

        /// <summary>Removes local paths and coordinate pairs from any log message.</summary>
        internal static string Sanitize(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;
            string clean = WindowsPath.Replace(message, "<path>");
            return CoordinatePair.Replace(clean, "<coord>");
        }

        /// <summary>Extra redaction for opt-in verbose diagnostics.</summary>
        internal static string SanitizeDiagnostic(string message)
        {
            string clean = Sanitize(message);
            return DecimalValue.Replace(clean, "<num>");
        }

        /// <summary>Opaque label for an external controller identifier.</summary>
        internal static string ControllerLabel(string id)
        {
            return string.IsNullOrEmpty(id) ? "<none>" : "<controller>";
        }
    }
}
