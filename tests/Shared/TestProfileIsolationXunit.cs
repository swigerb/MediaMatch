using System.Reflection;
using Xunit.Sdk;

[assembly: MediaMatch.Tests.ValidateTestProfileIsolationAttribute]

namespace MediaMatch.Tests;

[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class ValidateTestProfileIsolationAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest) =>
        TestProfileIsolation.ValidateCurrentEnvironment();

    public override void After(MethodInfo methodUnderTest) =>
        TestProfileIsolation.ValidateCurrentEnvironment();
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SymlinkFactAttribute : FactAttribute
{
    internal const string ForceDenialVariable =
        "MEDIAMATCH_TEST_FORCE_SYMLINK_DENIAL";

    public SymlinkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(ForceDenialVariable) == "1")
        {
            Skip = "The host does not grant symlink privilege: forced denial probe.";
            return;
        }

        var probeRoot = Directory.CreateTempSubdirectory(
            "MediaMatch-symlink-probe-");
        var targetPath = Path.Combine(probeRoot.FullName, "target");
        var linkPath = Path.Combine(probeRoot.FullName, "link");
        try
        {
            Directory.CreateDirectory(targetPath);
            Directory.CreateSymbolicLink(linkPath, targetPath);
        }
        catch (IOException exception)
        {
            Skip = $"The host does not permit symlink creation: {exception.Message}";
        }
        catch (UnauthorizedAccessException exception)
        {
            Skip = $"The host does not grant symlink privilege: {exception.Message}";
        }
        finally
        {
            probeRoot.Delete(recursive: true);
        }
    }
}
