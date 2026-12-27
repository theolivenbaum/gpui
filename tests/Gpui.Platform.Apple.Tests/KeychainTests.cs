namespace Gpui.Platform.Apple.Tests;

/// <summary>Ports of Rust's <c>keychain.rs</c> tests: how Security statuses become results and errors.</summary>
public sealed class KeychainTests
{
    [Fact]
    public void ReadDistinguishesAbsenceAndCancellationFromErrors()
    {
        Assert.True(Keychain.ReadStatus(Keychain.ErrSecSuccess));
        Assert.False(Keychain.ReadStatus(Keychain.ErrSecItemNotFound));
        KeychainException cancelled = Assert.Throws<KeychainException>(() => Keychain.ReadStatus(Keychain.ErrSecUserCanceled));
        Assert.True(cancelled.UserCanceled);
        Assert.Equal(KeychainOperation.Read, cancelled.Operation);
        Assert.Equal("Keychain access was cancelled.", cancelled.Message);
        KeychainException failed = Assert.Throws<KeychainException>(() => Keychain.ReadStatus(Keychain.ErrSecAuthFailed));
        Assert.False(failed.UserCanceled);
        Assert.Equal((KeychainOperation.Read, Keychain.ErrSecAuthFailed), (failed.Operation, failed.Status));
    }

    [Fact]
    public void PlatformErrorKeepsNativeOperationAndStatus()
    {
        KeychainException error = Assert.Throws<KeychainException>(() => Keychain.CheckStatus(KeychainOperation.Update, Keychain.ErrSecAuthFailed));
        Assert.Equal((KeychainOperation.Update, Keychain.ErrSecAuthFailed), (error.Operation, error.Status));
        Assert.Equal("keychain Update failed with OSStatus -25293", error.Message);
    }

    [Fact]
    public void DeletePreservesTheMissingItemError()
    {
        Keychain.CheckStatus(KeychainOperation.Delete, Keychain.ErrSecSuccess);
        foreach (int status in new[] { Keychain.ErrSecItemNotFound, Keychain.ErrSecAuthFailed })
        {
            KeychainException error = Assert.Throws<KeychainException>(() => Keychain.CheckStatus(KeychainOperation.Delete, status));
            Assert.Equal((KeychainOperation.Delete, status), (error.Operation, error.Status));
        }
        Assert.True(Assert.Throws<KeychainException>(() => Keychain.CheckStatus(KeychainOperation.Delete, Keychain.ErrSecUserCanceled)).UserCanceled);
    }

    [Fact]
    public void CreateReportsExistingItemsWithoutError()
    {
        Assert.True(Keychain.CreateStatus(Keychain.ErrSecSuccess));
        Assert.False(Keychain.CreateStatus(Keychain.ErrSecDuplicateItem));
        KeychainException error = Assert.Throws<KeychainException>(() => Keychain.CreateStatus(Keychain.ErrSecItemNotFound));
        Assert.Equal((KeychainOperation.Create, Keychain.ErrSecItemNotFound), (error.Operation, error.Status));
    }
}
