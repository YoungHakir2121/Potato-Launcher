using PotatoLauncher.Core.Services;
using Xunit;

namespace PotatoLauncher.Tests.Accounts;

public sealed class OfflineAccountServiceTests
{
    [Fact]
    public void CreatesStableJavaCompatibleUuid()
    {
        var first = OfflineAccountService.CreateJavaOfflineUuid("Steve");
        var second = OfflineAccountService.CreateJavaOfflineUuid("Steve");

        Assert.Equal("5627dd98-e6be-3c21-b8a8-e92344183641", first);
        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("Player_01")]
    [InlineData("abcdefghijklmnop")]
    public void AcceptsValidOfflineNames(string name)
    {
        var service = new OfflineAccountService();
        Assert.True(service.IsValidName(name));
        Assert.Equal(name, service.Create(name).Name);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("name with spaces")]
    [InlineData("имя")]
    [InlineData("abcdefghijklmnopq")]
    public void RejectsInvalidOfflineNames(string name)
    {
        var service = new OfflineAccountService();
        Assert.False(service.IsValidName(name));
        Assert.Throws<ArgumentException>(() => service.Create(name));
    }
}
