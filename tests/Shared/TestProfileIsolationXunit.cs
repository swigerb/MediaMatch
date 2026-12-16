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
