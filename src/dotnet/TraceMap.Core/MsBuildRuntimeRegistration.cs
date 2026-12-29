using Microsoft.Build.Locator;

namespace TraceMap.Core;

internal static class MsBuildRuntimeRegistration
{
    private static readonly object RegistrationLock = new();

    private static string? registeredPath;

    public static bool TryRegister(string repoPath, out string? error)
    {
        lock (RegistrationLock)
        {
            try
            {
                // SDK selection follows the scan root, but registration is process-wide.
                var instance = MSBuildLocator.QueryVisualStudioInstances(new VisualStudioInstanceQueryOptions
                {
                    DiscoveryTypes = DiscoveryType.DotNetSdk,
                    WorkingDirectory = Path.GetFullPath(repoPath)
                }).FirstOrDefault();
                if (instance is null)
                {
                    error = "No compatible SDK was found for the scan root.";
                    return false;
                }

                if (!MSBuildLocator.IsRegistered)
                {
                    MSBuildLocator.RegisterInstance(instance);
                    registeredPath = instance.MSBuildPath;
                }
                else if (!string.Equals(registeredPath, instance.MSBuildPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    error = "The registered MSBuild runtime cannot be verified for this scan root. Use a separate process.";
                    return false;
                }
                error = null;
                return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException or FileNotFoundException)
            {
                error = exception.Message;
                return false;
            }
        }
    }
}
