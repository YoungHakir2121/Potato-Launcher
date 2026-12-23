using PotatoLauncher.Infrastructure.Storage;
using Xunit;

namespace PotatoLauncher.Tests.Java;

public sealed class JavaRuntimeManagerTests
{
    [Theory]
    [InlineData("java.specification.version = 1.8\nos.arch = amd64", 8, "amd64")]
    [InlineData("java.specification.version = 17\nos.arch = x86_64", 17, "x86_64")]
    [InlineData("java.specification.version = 21\nos.arch = aarch64", 21, "aarch64")]
    [InlineData("java.specification.version = 25.0.1\nos.arch = amd64", 25, "amd64")]
    public void ParseRuntimeProperties_ReadsMajorVersionAndArchitecture(
        string output,
        int expectedMajor,
        string expectedArchitecture)
    {
        var result = JavaRuntimeManager.ParseRuntimeProperties(output);

        Assert.Equal(expectedMajor, result.MajorVersion);
        Assert.Equal(expectedArchitecture, result.Architecture);
    }

    [Theory]
    [InlineData(8, "amd64", true)]
    [InlineData(17, "x86_64", true)]
    [InlineData(21, "aarch64", false)]
    [InlineData(17, "x86", false)]
    public void IsCompatible_RequiresExactMajorAnd64BitX64(
        int major,
        string architecture,
        bool expected)
    {
        var runtime = new JavaRuntimeInfo(
            @"C:\Java\bin\javaw.exe",
            major,
            architecture,
            architecture is "amd64" or "x86_64",
            IsManaged: false);

        Assert.Equal(expected, JavaRuntimeManager.IsCompatible(runtime, major));
        Assert.False(JavaRuntimeManager.IsCompatible(runtime, major + 1));
    }

    [Fact]
    public void ParseRuntimeProperties_RejectsOutputWithoutRequiredProperties()
    {
        Assert.Throws<InvalidDataException>(() =>
            JavaRuntimeManager.ParseRuntimeProperties("openjdk version \"21.0.1\""));
    }
}
