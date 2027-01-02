using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class MsBuildRuntimeRegistrationTests
{
    [Fact]
    public void Previously_registered_runtime_does_not_override_a_missing_repository_sdk()
    {
        using var valid = new TempDirectory();
        using var unavailable = new TempDirectory();
        File.WriteAllText(Path.Combine(unavailable.Path, "global.json"),
            """{"sdk":{"version":"999.0.100","rollForward":"disable"}}""");

        Assert.True(MsBuildRuntimeRegistration.TryRegister(valid.Path, out var error), error);
        Assert.False(MsBuildRuntimeRegistration.TryRegister(unavailable.Path, out _));
        Assert.True(MsBuildRuntimeRegistration.TryRegister(valid.Path, out error), error);
    }
}
