// Calls here are bounded by the bus's own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Diagnostics;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux.Tests;

/// <summary>
/// The app services Rust's LinuxPlatform shares between connections: credentials in the Secret Service (against a
/// fake keyring on a private bus), the restart script and URL scheme registration.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class AppServicesTests(DBusDaemonFixture fixture) : IClassFixture<DBusDaemonFixture>
{
    private string Bus => fixture.Daemon.RequireBus();

    [Fact]
    public async Task CredentialsRoundTripThroughTheDefaultCollection()
    {
        await using FakeSecretService keyring = await FakeSecretService.StartAsync(Bus);
        var service = new SecretService(Bus);

        Assert.Null(await service.ReadAsync("com.example:host"));
        await service.WriteAsync("com.example:host", "alice", [1, 2, 3]);
        FakeSecretService.Item item = Assert.Single(keyring.Items);
        Assert.Equal("com.example:host", item.Label);
        Assert.Equal(new Dictionary<string, string> { ["credential-key"] = "com.example:host", ["username"] = "alice" }, item.Attributes);
        Assert.All(keyring.SessionAlgorithms, a => Assert.Equal("plain", a));

        Credentials? read = await service.ReadAsync("com.example:host");
        Assert.Equal("alice", read!.Username);
        Assert.Equal([1, 2, 3], read.Password);

        // Writing again with the same attributes replaces the item (Rust passes replace = true).
        await service.WriteAsync("com.example:host", "alice", [4]);
        Assert.Equal([4], Assert.Single(keyring.Items).Secret);

        await service.DeleteAsync("com.example:host");
        Assert.Empty(keyring.Items);
        Assert.Null(await service.ReadAsync("com.example:host"));
        // Deleting what isn't there succeeds, as in Rust.
        await service.DeleteAsync("com.example:host");
    }

    [Fact]
    public async Task ALockedKeyringIsUnlockedThroughItsPrompt()
    {
        await using FakeSecretService keyring = await FakeSecretService.StartAsync(Bus);
        keyring.Locked = true;
        var service = new SecretService(Bus);
        await service.WriteAsync("k", "bob", [9]);
        Assert.Equal(1, keyring.PromptsShown);
        Assert.Equal("bob", (await service.ReadAsync("k"))!.Username);
    }

    [Fact]
    public async Task DismissingThePromptFailsTheCall()
    {
        await using FakeSecretService keyring = await FakeSecretService.StartAsync(Bus);
        keyring.Locked = true;
        keyring.DismissPrompt = true;
        var service = new SecretService(Bus);
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.WriteAsync("k", "bob", [9]));
        Assert.Empty(keyring.Items);
    }

    [Fact]
    public async Task WithoutAKeyringCallsFail()
    {
        var service = new SecretService(Bus);
        DBusException error = await Assert.ThrowsAsync<DBusException>(() => service.ReadAsync("k"));
        Assert.Equal(DBusException.ServiceUnknown, error.ErrorName);
    }

    [Fact]
    public async Task RegisteringAUrlSchemeIsUnimplementedAsInRust() =>
        Assert.Equal("register_url_scheme unimplemented",
            (await Assert.ThrowsAsync<NotSupportedException>(() => LinuxAppServices.RegisterUrlScheme("myapp"))).Message);

    [Fact]
    public async Task TheRestartScriptWaitsForTheOldProcessThenRunsTheAppWithItsArguments()
    {
        string directory = Directory.CreateTempSubdirectory("gpui-restart-").FullName;
        string marker = Path.Combine(directory, "ran");
        // The "old app": alive until its stdin closes.
        using Process old = Process.Start(new ProcessStartInfo("cat") { UseShellExecute = false, RedirectStandardInput = true })!;
        var start = new ProcessStartInfo("/usr/bin/env") { UseShellExecute = false };
        foreach (string arg in (string[])["bash", "-c", LinuxAppServices.RestartScript, old.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "/bin/sh", "-c", "echo \"$0 $1\" > \"$2\"", "a b", "$c", marker])
        {
            start.ArgumentList.Add(arg);
        }
        using Process restart = Process.Start(start)!;
        Assert.False(restart.WaitForExit(300), "the script didn't wait for the old process");
        Assert.False(File.Exists(marker));
        old.StandardInput.Close();
        await restart.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        // Arguments arrive verbatim, without shell interpolation.
        Assert.Equal("a b $c\n", File.ReadAllText(marker));
        Directory.Delete(directory, true);
    }

    [Fact]
    public void RestartQuitsOnceTheScriptIsStarted()
    {
        int quits = 0;
        // A binary that doesn't exist: the script starts (and fails after this process exits), so the app quits.
        LinuxAppServices.Restart("/nonexistent/gpui-app", ["--flag"], () => quits++);
        Assert.Equal(1, quits);
    }
}
