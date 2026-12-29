using Microsoft.Win32;

namespace DeskFlow.Services;

internal interface IStartupRegistryStore
{
    string? ReadCommand();
    bool WriteCommand(string command);
    bool DeleteCommand();
}

internal enum StartupReconcileOutcome
{
    NotConfigured,
    AlreadyCurrent,
    Migrated,
    SkippedNonReleaseBuild,
    SkippedForeignEntry,
    Failed
}

internal static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskLattice";
    internal const string CanonicalExeFileName = "DeskLattice.exe";

    // Known legacy & formal release subpaths relative to the project root directory (P1-5).
    private static readonly string[] KnownLegacyRelativePaths =
    [
        @"dist\DeskFlow-Single\DeskFlow.exe",
        @"dist\DeskFlow-M2\DeskFlow.exe",
        @"dist\Stage\DeskFlow.exe",
        @"dist\DeskFlow-App\DeskFlow.exe"
    ];

    private sealed class WindowsStartupRegistryStore : IStartupRegistryStore
    {
        public string? ReadCommand()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
                return key?.GetValue(ValueName) as string;
            }
            catch { return null; }
        }

        public bool WriteCommand(string command)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
                if (key is null) return false;
                key.SetValue(ValueName, command);
                return true;
            }
            catch { return false; }
        }

        public bool DeleteCommand()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
                key?.DeleteValue(ValueName, false);
                return true;
            }
            catch { return false; }
        }
    }

    private static readonly IStartupRegistryStore DefaultStore = new WindowsStartupRegistryStore();

    internal static bool IsDebugBuild
    {
        get
        {
#if DEBUG
            return true;
#else
            return false;
#endif
        }
    }

    internal static string? ExtractExecutablePath(string? rawCommand)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) return null;
        string trimmed = rawCommand.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed[1..end] : null;
        }
        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    /// <summary>
    /// Unified release-process guard (P1-5): Debug builds, test runners, dotnet hosts, bin/obj outputs,
    /// and temp paths are strictly forbidden from creating, modifying, OR deleting HKCU Run entries.
    /// </summary>
    internal static bool IsEligibleReleaseExecutable(string? exePath, bool? debugOverride = null)
    {
        if (debugOverride ?? IsDebugBuild) return false;
        if (string.IsNullOrWhiteSpace(exePath) || !Path.IsPathFullyQualified(exePath)) return false;
        if (!Path.GetFileName(exePath).Equals(CanonicalExeFileName, StringComparison.OrdinalIgnoreCase))
            return false;

        string normalized;
        try { normalized = Path.GetFullPath(exePath); }
        catch { return false; }

        string[] forbiddenSegments = [@"\bin\", @"\obj\", @"\tests\", @"\temp\"];
        if (forbiddenSegments.Any(seg => normalized.Contains(seg, StringComparison.OrdinalIgnoreCase)))
            return false;

        string tempRoot = Path.GetFullPath(Path.GetTempPath());
        if (normalized.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    /// <summary>
    /// P1-5: Never identifies project ownership solely by filename "DeskFlow.exe".
    /// Matches ONLY the canonical release root exe OR known legacy release paths relative to that root.
    /// </summary>
    internal static bool IsOwnedProjectStartupPath(string? configuredExePath, string canonicalReleaseExePath)
    {
        if (string.IsNullOrWhiteSpace(configuredExePath) || !Path.IsPathFullyQualified(configuredExePath))
            return false;

        string normalizedConfigured, normalizedCanonical;
        try
        {
            normalizedConfigured = Path.GetFullPath(configuredExePath);
            normalizedCanonical = Path.GetFullPath(canonicalReleaseExePath);
        }
        catch { return false; }

        if (string.Equals(normalizedConfigured, normalizedCanonical, StringComparison.OrdinalIgnoreCase))
            return true;

        string? rootDir = Path.GetDirectoryName(normalizedCanonical);
        if (string.IsNullOrWhiteSpace(rootDir)) return false;

        // Support canonical exe being either at project root OR inside dist\DeskFlow-App\
        var candidateRoots = new List<string> { rootDir };
        var parent1 = Directory.GetParent(rootDir);
        var parent2 = parent1?.Parent;
        if (parent1 is not null && parent1.Name.Equals("dist", StringComparison.OrdinalIgnoreCase) && parent2 is not null)
            candidateRoots.Add(parent2.FullName);

        foreach (var candidateRoot in candidateRoots)
        {
            string rootExe = Path.GetFullPath(Path.Combine(candidateRoot, CanonicalExeFileName));
            if (string.Equals(normalizedConfigured, rootExe, StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var relative in KnownLegacyRelativePaths)
            {
                string knownLegacy = Path.GetFullPath(Path.Combine(candidateRoot, relative));
                if (string.Equals(normalizedConfigured, knownLegacy, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    internal static bool IsEnabled(IStartupRegistryStore? store = null) =>
        !string.IsNullOrWhiteSpace((store ?? DefaultStore).ReadCommand());

    internal static string? GetConfiguredExecutablePath(IStartupRegistryStore? store = null) =>
        ExtractExecutablePath((store ?? DefaultStore).ReadCommand());

    /// <summary>
    /// Unified guard for BOTH enabling and disabling startup (P1-5).
    /// Disabling also verifies the existing entry belongs to DeskFlow before deleting it.
    /// </summary>
    internal static bool SetEnabled(
        bool enabled,
        IStartupRegistryStore? store = null,
        string? exeOverride = null,
        bool? debugOverride = null)
    {
        string? currentExe = exeOverride ?? Environment.ProcessPath;
        if (!IsEligibleReleaseExecutable(currentExe, debugOverride))
            return false;

        var reg = store ?? DefaultStore;
        string fullCurrent = Path.GetFullPath(currentExe!);

        if (!enabled)
        {
            string? raw = reg.ReadCommand();
            if (string.IsNullOrWhiteSpace(raw)) return true;
            string? configured = ExtractExecutablePath(raw);
            if (!IsOwnedProjectStartupPath(configured, fullCurrent))
                return false;
            return reg.DeleteCommand();
        }

        string? existingRaw = reg.ReadCommand();
        if (!string.IsNullOrWhiteSpace(existingRaw))
        {
            string? existingExe = ExtractExecutablePath(existingRaw);
            if (!IsOwnedProjectStartupPath(existingExe, fullCurrent))
                return false;
        }
        return reg.WriteCommand($"\"{fullCurrent}\"");
    }

    internal static StartupReconcileOutcome ReconcileExistingEntry(
        IStartupRegistryStore? store = null,
        string? currentExeOverride = null,
        bool? debugOverride = null)
    {
        var reg = store ?? DefaultStore;
        string? raw = reg.ReadCommand();
        if (string.IsNullOrWhiteSpace(raw)) return StartupReconcileOutcome.NotConfigured;

        string? currentExe = currentExeOverride ?? Environment.ProcessPath;
        if (!IsEligibleReleaseExecutable(currentExe, debugOverride))
            return StartupReconcileOutcome.SkippedNonReleaseBuild;

        string fullCurrent = Path.GetFullPath(currentExe!);
        string? configuredExe = ExtractExecutablePath(raw);
        if (!IsOwnedProjectStartupPath(configuredExe, fullCurrent))
            return StartupReconcileOutcome.SkippedForeignEntry;

        string fullConfigured = Path.GetFullPath(configuredExe!);
        if (string.Equals(fullConfigured, fullCurrent, StringComparison.OrdinalIgnoreCase))
            return StartupReconcileOutcome.AlreadyCurrent;

        return reg.WriteCommand($"\"{fullCurrent}\"")
            ? StartupReconcileOutcome.Migrated
            : StartupReconcileOutcome.Failed;
    }
}
