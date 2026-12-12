using PotatoLauncher.Core.Models;

namespace PotatoLauncher.LauncherEngine.Launch;

public static class OfflineGameArguments
{
    public static IReadOnlyList<string> Create(OfflineAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        return
        [
            "--username", account.Name,
            "--uuid", account.Uuid,
            "--accessToken", "0",
            "--userType", "legacy",
            "--userProperties", "{}"
        ];
    }
}
